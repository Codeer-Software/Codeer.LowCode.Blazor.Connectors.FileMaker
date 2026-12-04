using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Net;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// モック + 本物のコネクター + 本体の ModuleDataIO で、作成・更新・削除・エラー・障害を端から端まで確かめる。
    /// 結果はモックの中身 (GetRows / GetRow) と送った要求 (Requests) で確かめる。
    /// </summary>
    public class MockWriteTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        Task<List<ModuleSubmitResult>> SubmitAsync(ModuleSubmitData data) => _h.IO.SubmitWithTransactionAsync(new() { data });

        async Task<ModuleSubmitResult> AddAsync(string module, Action<ModuleData> fill)
        {
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = tempId;
            fill(data);
            return (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = tempId.Value!, Add = new() { data } })).Single();
        }

        async Task<ModuleSubmitResult> UpdateAsync(string module, string id, Action<ModuleData> fill)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            fill(data);
            return (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } })).Single();
        }

        async Task<ModuleSubmitResult> DeleteAsync(string module, string id, OptimisticLockingFieldData? locking = null)
            => (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = id, Delete = new() { new ModuleDeleteInfo { ModuleName = module, Id = id, OptimisticLockingFieldData = locking } } })).Single();

        async Task<ModuleData?> DetailAsync(string module, string id)
        {
            var condition = new SearchCondition(module) { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = id }) };
            return (await _h.IO.GetListAsync(condition, 0)).Items.SingleOrDefault();
        }

        /// <summary>記録した要求の本文 (キー → 値の JSON の形。文字は \u のエスケープを戻して "..." で囲む)。</summary>
        static Dictionary<string, string> BodyText(global::FileMaker.Mock.MockRecordedRequest request)
            => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.Body!)!
                .ToDictionary(e => e.Key, e => e.Value.ValueKind == JsonValueKind.String ? "\"" + e.Value.GetString() + "\"" : e.Value.GetRawText());

        static void AssertSucceeded(ModuleSubmitResult result) => Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);

        static FileMakerException? FindFileMakerException(Exception? e)
        {
            for (; e != null; e = e.InnerException) if (e is FileMakerException fm) return fm;
            return null;
        }

        // ---------------------------------------------------------------- 作成

        [Test]
        public async Task シリアル採番の作成は返ったIdがモックの行と一致する()
        {
            var before = _h.Rows("Orders").Count;

            var result = await AddAsync("Order", e =>
            {
                e.Fields["Customer"] = new LinkFieldData { Value = "C-003" };
                e.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 11, 16) };
                e.Fields["Amount"] = new NumberFieldData { Value = 1234.5m };
                e.Fields["Note"] = new TextFieldData { Value = "新規 'テスト'" };
                e.Fields["Version"] = new NumberFieldData { Value = 1 };
                e.Fields["Deleted"] = new BooleanFieldData { Value = false };
            });

            AssertSucceeded(result);
            Assert.That(result.DestinationId, Is.EqualTo("1026"));
            var rows = _h.Rows("Orders");
            Assert.That(rows, Has.Count.EqualTo(before + 1));
            var row = _h.Mock.GetRow("Orders", 1026)!;
            Assert.That(row["CustomerID"], Is.EqualTo("C-003"));
            Assert.That(row["OrderDate"], Is.EqualTo(new DateOnly(2026, 11, 16)));
            Assert.That(row["Amount"], Is.EqualTo(1234.5m));
            Assert.That(row["Note"], Is.EqualTo("新規 'テスト'"));
            Assert.That(row["Deleted"], Is.EqualTo(0m));
            Assert.That(row["AmountWithTax"], Is.EqualTo(1358m));
            //作成は return=representation で 1 回だけ POST (キーは送らない)
            var post = _h.WriteRequests.Single();
            Assert.That(post.Method, Is.EqualTo("POST"));
            Assert.That(post.Prefer, Is.EqualTo("return=representation"));
            Assert.That(BodyText(post).Keys, Is.EquivalentTo(new[] { "CustomerID", "OrderDate", "Amount", "Note", "Version", "Deleted" }));
            //数字は文字で送る (Content-Type の IEEE754Compatible=true。JSON の数にすると実物は 6 桁に丸める)
            Assert.That(BodyText(post)["Deleted"], Is.EqualTo("\"0\""));
            Assert.That(post.ContentType, Is.EqualTo("application/json; IEEE754Compatible=true"));
            Assert.That(BodyText(post)["OrderDate"], Is.EqualTo("\"2026-11-16\""));
            //読み直しても同じ
            var read = (await DetailAsync("Order", "1026"))!;
            Assert.That(Field<LinkFieldData>(read, "Customer")!.DisplayText, Is.EqualTo("ガンマ工業株式会社"));
        }

        [Test]
        public async Task UUID採番の作成は返ったIdがモックの行と一致する()
        {
            var result = await AddAsync("OrderLine", e =>
            {
                e.Fields["Order"] = new LinkFieldData { Value = "1002" };
                e.Fields["Product"] = new LinkFieldData { Value = "P-400" };
                e.Fields["Quantity"] = new NumberFieldData { Value = 3 };
                e.Fields["ReceivedTime"] = new TimeFieldData { Value = new TimeOnly(8, 45, 30) };
            });

            AssertSucceeded(result);
            var row = _h.Rows("OrderLines").Last();
            Assert.That(result.DestinationId, Is.EqualTo(row["LineID"]));
            Assert.That(Guid.TryParse(result.DestinationId, out _), Is.True);
            Assert.That(row["OrderID"], Is.EqualTo(1002m));
            Assert.That(row["ProductCode"], Is.EqualTo("P-400"));
            Assert.That(row["Quantity"], Is.EqualTo(3m));
            Assert.That(row["受け取り時刻"], Is.EqualTo(new TimeOnly(8, 45, 30)));
            Assert.That(row["UnitPrice"], Is.Null);
            //数字の列へのリンクの値は数値で送る
            Assert.That(BodyText(_h.WriteRequests.Single())["OrderID"], Is.EqualTo("\"1002\""));
        }

        [Test]
        public async Task 手入力のキーの作成は送ったキーがIdになる()
        {
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = "C-100" };
            data.Fields["CompanyName"] = new TextFieldData { Value = "株式会社テスト (O'Neil)" };
            data.Fields["ContactName"] = new TextFieldData { Value = "Test T." };
            data.Fields["CreditLimit"] = new NumberFieldData { Value = 12.25m };
            data.Fields["IsActive"] = new BooleanFieldData { Value = true };
            data.Fields["LastUpdated"] = new DateTimeFieldData { Value = new DateTime(2026, 3, 4, 5, 6, 7) };

            var result = (await SubmitAsync(new ModuleSubmitData { ModuleName = "Customer", Id = "C-100", Add = new() { data } })).Single();

            AssertSucceeded(result);
            Assert.That(result.DestinationId, Is.EqualTo("C-100"));
            var row = _h.Mock.GetRow("Customers", "C-100")!;
            Assert.That(row["会社名"], Is.EqualTo("株式会社テスト (O'Neil)"));
            Assert.That(row["Contact Name"], Is.EqualTo("Test T."));
            Assert.That(row["CreditLimit"], Is.EqualTo(12.25m));
            Assert.That(row["IsActive"], Is.EqualTo(1m));
            //タイムスタンプは壁時計の値のまま (UTC に変換しない)
            Assert.That(row["UpdatedAt"], Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7)));
            Assert.That(BodyText(_h.WriteRequests.Single())["UpdatedAt"], Is.EqualTo("\"2026-03-04T05:06:07Z\""));
            Assert.That(BodyText(_h.WriteRequests.Single())["CustomerID"], Is.EqualTo("\"C-100\""));
        }

        [Test]
        public async Task 値の無い項目は作成で送らずモックの行は空欄()
        {
            var result = await AddAsync("Product", e =>
            {
                e.Fields["Id"] = new IdFieldData { Value = "P-900" };
                e.Fields["ProductName"] = new TextFieldData { Value = "名前だけの商品" };
                e.Fields["Category"] = new TextFieldData { Value = null };
                e.Fields["UnitPrice"] = new NumberFieldData { Value = null };
                e.Fields["Discontinued"] = new BooleanFieldData { Value = null };
                e.Fields["ReleaseDate"] = new DateFieldData { Value = null };
            });

            AssertSucceeded(result);
            Assert.That(BodyText(_h.WriteRequests.Single()).Keys, Is.EquivalentTo(new[] { "ProductCode", "ProductName" }));
            var row = _h.Mock.GetRow("Products", "P-900")!;
            Assert.That((row["Category"], row["UnitPrice"], row["Discontinued"], row["発売日"]), Is.EqualTo(((object?)null, (object?)null, (object?)null, (object?)null)));
        }

        [Test]
        public async Task 日付と時刻とタイムスタンプは書いて読んでも同じ値()
        {
            var product = await AddAsync("Product", e =>
            {
                e.Fields["Id"] = new IdFieldData { Value = "P-901" };
                e.Fields["ProductName"] = new TextFieldData { Value = "日付の往復" };
                e.Fields["ReleaseDate"] = new DateFieldData { Value = new DateOnly(2027, 2, 28) };
            });
            var line = await AddAsync("OrderLine", e =>
            {
                e.Fields["Order"] = new LinkFieldData { Value = "1001" };
                e.Fields["ReceivedTime"] = new TimeFieldData { Value = new TimeOnly(23, 59, 59) };
            });
            AssertSucceeded(await UpdateAsync("Customer", "C-020", e => e.Fields["LastUpdated"] = new DateTimeFieldData { Value = new DateTime(2026, 12, 31, 23, 59, 58) }));
            AssertSucceeded(product);
            AssertSucceeded(line);

            Assert.That(_h.Mock.GetRow("Products", "P-901")!["発売日"], Is.EqualTo(new DateOnly(2027, 2, 28)));
            Assert.That(_h.Mock.GetRow("OrderLines", line.DestinationId)!["受け取り時刻"], Is.EqualTo(new TimeOnly(23, 59, 59)));
            Assert.That(_h.Mock.GetRow("Customers", "C-020")!["UpdatedAt"], Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 58)));
            Assert.That(Field<DateFieldData>((await DetailAsync("Product", "P-901"))!, "ReleaseDate")!.Value, Is.EqualTo(new DateOnly(2027, 2, 28)));
            Assert.That(Field<TimeFieldData>((await DetailAsync("OrderLine", line.DestinationId))!, "ReceivedTime")!.Value, Is.EqualTo(new TimeOnly(23, 59, 59)));
            Assert.That(Field<DateTimeFieldData>((await DetailAsync("Customer", "C-020"))!, "LastUpdated")!.Value, Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 58)));
        }

        [Test]
        public async Task 小数秒は書いて読んでも同じ値()
        {
            var line = await AddAsync("OrderLine", e =>
            {
                e.Fields["Order"] = new LinkFieldData { Value = "1001" };
                e.Fields["ReceivedTime"] = new TimeFieldData { Value = new TimeOnly(8, 45, 30, 125) };
            });
            AssertSucceeded(line);
            AssertSucceeded(await UpdateAsync("Customer", "C-020", e => e.Fields["LastUpdated"] = new DateTimeFieldData { Value = new DateTime(2026, 12, 31, 23, 59, 58, 750) }));

            Assert.That(_h.Mock.GetRow("OrderLines", line.DestinationId)!["受け取り時刻"], Is.EqualTo(new TimeOnly(8, 45, 30, 125)));
            Assert.That(_h.Mock.GetRow("Customers", "C-020")!["UpdatedAt"], Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 58, 750)));
            Assert.That(Field<TimeFieldData>((await DetailAsync("OrderLine", line.DestinationId))!, "ReceivedTime")!.Value, Is.EqualTo(new TimeOnly(8, 45, 30, 125)));
            Assert.That(Field<DateTimeFieldData>((await DetailAsync("Customer", "C-020"))!, "LastUpdated")!.Value, Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 58, 750)));
        }

        [Test]
        public async Task 小数秒つきのタイムスタンプの楽観ロックで更新できる()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                var m = new Codeer.LowCode.Blazor.Repository.Design.ModuleDesign { Name = "CustomerLocked", DataSourceName = "FM", DbTable = "Customers", CanCreate = true, CanUpdate = true, CanDelete = true };
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.IdFieldDesign { Name = "Id", DbColumn = "CustomerID", IsManualInput = true });
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.TextFieldDesign { Name = "Status", DbColumn = "Status" });
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "UpdatedAt" });
                ((IEditableModuleDesign)d.Modules).Add(m);
            });
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "Z-2", ["会社名"] = "x", ["UpdatedAt"] = new DateTime(2026, 3, 4, 5, 6, 7, 250) });
            var row = (await DetailAsync("CustomerLocked", "Z-2"))!;

            var result = await UpdateAsync("CustomerLocked", "Z-2", e =>
            {
                e.Fields["Status"] = new TextFieldData { Value = "Changed" };
                e.Fields[SystemFieldNames.OptimisticLocking] = row.Fields[SystemFieldNames.OptimisticLocking];
            });

            AssertSucceeded(result);
            Assert.That(_h.Mock.GetRow("Customers", "Z-2")!["Status"], Is.EqualTo("Changed"));
        }

        // ---------------------------------------------------------------- 更新・空欄・削除

        [Test]
        public async Task 手入力のキーを変える更新は新しいキーになる()
        {
            var data = new ModuleData { Name = "Customer" };
            //画面でキーを打ち変えたときにクライアントが送る形
            data.Fields["Id"] = new IdFieldData { Value = "@replace:C-020->C-100" };
            data.Fields["CompanyName"] = new TextFieldData { Value = "キーの変更" };

            var result = (await SubmitAsync(new ModuleSubmitData { ModuleName = "Customer", Id = "C-020", Update = new() { data } })).Single();

            AssertSucceeded(result);
            Assert.That(_h.Mock.GetRow("Customers", "C-020"), Is.Null);
            Assert.That(_h.Mock.GetRow("Customers", "C-100")!["会社名"], Is.EqualTo("キーの変更"));
            var patch = _h.WriteRequests.Single();
            Assert.That(patch.Segments[1], Is.EqualTo("Customers('C-020')"));
            Assert.That(BodyText(patch)["CustomerID"], Is.EqualTo("\"C-100\""));
        }

        [Test]
        public async Task 更新は変えた項目だけをPATCHする()
        {
            var before = _h.Mock.GetRow("Orders", 1004)!;

            var result = await UpdateAsync("Order", "1004", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "変更後" };
                e.Fields["Amount"] = new NumberFieldData { Value = 99.5m };
            });

            AssertSucceeded(result);
            var patch = _h.WriteRequests.Single();
            Assert.That(patch.Method, Is.EqualTo("PATCH"));
            Assert.That(patch.Segments[1], Is.EqualTo("Orders(1004)"));
            Assert.That(BodyText(patch), Is.EqualTo(new Dictionary<string, string> { ["Note"] = "\"変更後\"", ["Amount"] = "\"99.5\"" }));
            var after = _h.Mock.GetRow("Orders", 1004)!;
            Assert.That(after["Note"], Is.EqualTo("変更後"));
            Assert.That(after["Amount"], Is.EqualTo(99.5m));
            Assert.That(after["AmountWithTax"], Is.EqualTo(109m));
            //送っていない項目はそのまま
            foreach (var key in new[] { "CustomerID", "OrderDate", "Version", "Deleted" }) Assert.That(after[key], Is.EqualTo(before[key]), key);
        }

        [Test]
        public async Task 空欄にする更新はnullを送る()
        {
            var result = await UpdateAsync("Customer", "C-001", e =>
            {
                e.Fields["ContactName"] = new TextFieldData { Value = null };
                e.Fields["CreditLimit"] = new NumberFieldData { Value = null };
                e.Fields["LastUpdated"] = new DateTimeFieldData { Value = null };
            });

            AssertSucceeded(result);
            Assert.That(BodyText(_h.WriteRequests.Single()), Is.EqualTo(new Dictionary<string, string> { ["Contact Name"] = "null", ["CreditLimit"] = "null", ["UpdatedAt"] = "null" }));
            var row = _h.Mock.GetRow("Customers", "C-001")!;
            Assert.That((row["Contact Name"], row["CreditLimit"], row["UpdatedAt"]), Is.EqualTo(((object?)null, (object?)null, (object?)null)));
            Assert.That(row["会社名"], Is.EqualTo("株式会社アルファ商事"));
        }

        [TestCase("C-'01", "Customers('C-''01')")]
        [TestCase("顧客/01 (仮)", "Customers('顧客/01 (仮)')")]
        [TestCase("K+1&2=%3#4?5", "Customers('K+1&2=%3#4?5')")]
        public async Task 記号を含むキーの行も更新と削除ができる(string key, string segment)
        {
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = key, ["会社名"] = "記号のキー" });

            AssertSucceeded(await UpdateAsync("Customer", key, e => e.Fields["Status"] = new TextFieldData { Value = "Active" }));
            Assert.That(_h.Mock.GetRow("Customers", key)!["Status"], Is.EqualTo("Active"));
            AssertSucceeded(await DeleteAsync("Customer", key));
            Assert.That(_h.Mock.GetRow("Customers", key), Is.Null);
            Assert.That(_h.WriteRequests.Select(e => e.Segments[1]), Is.All.EqualTo(segment));
        }

        [Test]
        public async Task 削除はDELETEでモックの行が消える()
        {
            var result = await DeleteAsync("Order", "1001");

            AssertSucceeded(result);
            Assert.That(_h.Mock.GetRow("Orders", 1001), Is.Null);
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(24));
            var delete = _h.WriteRequests.Single();
            Assert.That((delete.Method, delete.Segments[1]), Is.EqualTo(("DELETE", "Orders(1001)")));
        }

        [Test]
        public async Task 無い行の更新は失敗し削除は0件として通る()
        {
            var updated = await UpdateAsync("Order", "9999", e => e.Fields["Note"] = new TextFieldData { Value = "x" });
            var deleted = await DeleteAsync("Order", "9999");

            Assert.That(updated.ExceptionMessage, Is.Not.Empty);
            //本体は物理削除の件数を見ない (DB で 0 行の delete と同じ)
            Assert.That(deleted.ExceptionMessage, Is.Empty);
            //モックは 404 を返す (FileMaker の行が無い)
            Assert.That(_h.WriteRequests.Select(e => e.Method + " " + e.Segments[1]), Is.EqualTo(new[] { "PATCH Orders(9999)", "DELETE Orders(9999)" }));
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(25));
        }

        [Test]
        public async Task 主キーの無い表はROWIDで更新と削除ができる()
        {
            AssertSucceeded(await UpdateAsync("AuditLog", "3", e => e.Fields["RecordKey"] = new TextFieldData { Value = "L-1" }));
            AssertSucceeded(await DeleteAsync("AuditLog", "5"));

            Assert.That(_h.Mock.GetRow("AuditLog", 3L)!["RecordKey"], Is.EqualTo("L-1"));
            Assert.That(_h.Mock.GetRow("AuditLog", 5L), Is.Null);
            Assert.That(_h.WriteRequests.Select(e => e.Method + " " + e.Segments[1]), Is.EqualTo(new[] { "PATCH AuditLog(3)", "DELETE AuditLog(5)" }));
        }

        [Test]
        public async Task 主キーの無い表の作成はROWIDがIdになる()
        {
            var result = await AddAsync("AuditLog", e =>
            {
                e.Fields["EventTime"] = new DateTimeFieldData { Value = new DateTime(2026, 11, 16, 9, 0, 0) };
                e.Fields["Action"] = new TextFieldData { Value = "Create" };
            });

            AssertSucceeded(result);
            Assert.That(result.DestinationId, Is.EqualTo("13"));
            Assert.That(_h.Mock.GetRow("AuditLog", 13L)!["Action"], Is.EqualTo("Create"));
        }

        // ---------------------------------------------------------------- 楽観ロック・論理削除

        [Test]
        public async Task 楽観ロックは版が合えば更新して版を上げる()
        {
            var result = await UpdateAsync("OrderLocked", "1003", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "ロックつき" };
                e.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(3m) };
            });

            AssertSucceeded(result);
            var row = _h.Mock.GetRow("Orders", 1003)!;
            Assert.That(row["Note"], Is.EqualTo("ロックつき"));
            Assert.That(row["Version"], Is.EqualTo(4m));
            //件数を数えずに、キーと版を $filter に書いた PATCH {表} 1 回 (If-Match なし)
            var patch = _h.WriteRequests.Single();
            Assert.That((patch.Method, patch.Segments[1]), Is.EqualTo(("PATCH", "Orders")));
            Assert.That(patch.Query["$filter"], Is.EqualTo("(\"OrderID\" eq 1003) and (\"Version\" eq 3)"));
            Assert.That(patch.IfMatch, Is.Null);
            Assert.That(BodyText(patch), Is.EqualTo(new Dictionary<string, string> { ["Note"] = "\"ロックつき\"", ["Version"] = "\"4\"" }));
            Assert.That(_h.Mock.Requests.Where(e => e.Segments.Count == 3 && e.Segments[2] == "$count"), Is.Empty);
        }

        [Test]
        public async Task 楽観ロックは版が古ければ競合のエラーで書かない()
        {
            var result = await UpdateAsync("OrderLocked", "1003", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "古い版から" };
                e.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(2m) };
            });

            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            //条件つきの PATCH は 0 件で、行は変わらない
            var patch = _h.WriteRequests.Single();
            Assert.That((patch.Method, patch.Segments[1]), Is.EqualTo(("PATCH", "Orders")));
            Assert.That(patch.Query["$filter"], Is.EqualTo("(\"OrderID\" eq 1003) and (\"Version\" eq 2)"));
            var row = _h.Mock.GetRow("Orders", 1003)!;
            Assert.That((row["Note"], row["Version"]), Is.EqualTo(("午前中に配送", 3m)));
        }

        [Test]
        public async Task 楽観ロックつきの無いキーの更新は失敗し行は作られない()
        {
            var result = await UpdateAsync("OrderLocked", "9999", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "無い行" };
                e.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(1m) };
            });

            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests.Single().Query["$filter"], Is.EqualTo("(\"OrderID\" eq 9999) and (\"Version\" eq 1)"));
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(25));
            Assert.That(_h.Mock.GetRow("Orders", 9999), Is.Null);
        }

        [Test]
        public async Task 同じ版からの2つの更新は片方だけが通る()
        {
            //画面を 2 つ開いて同じ版 (3) から保存した。先の保存で版が 4 になるので、後の保存は 0 件で失敗する
            var first = await UpdateAsync("OrderLocked", "1003", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "先の保存" };
                e.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(3m) };
            });
            var second = await UpdateAsync("OrderLocked", "1003", e =>
            {
                e.Fields["Note"] = new TextFieldData { Value = "後の保存" };
                e.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(3m) };
            });

            AssertSucceeded(first);
            Assert.That(second.ExceptionMessage, Is.Not.Empty);
            var row = _h.Mock.GetRow("Orders", 1003)!;
            Assert.That((row["Note"], row["Version"]), Is.EqualTo(("先の保存", 4m)));
        }

        [Test]
        public async Task 同じ版で同時に送った2つの条件つきの更新は片方だけが通る()
        {
            //条件の判定と書き込みが 1 要求の中なので、確かめてから書くまでの間に別の更新が入らない
            static ConnectorUpdateCommand Command(string note) => new()
            {
                TableName = "Orders",
                Key = new() { new ConnectorColumnValue { ColumnName = "OrderID", Value = 1003m } },
                Values = new() { new ConnectorColumnValue { ColumnName = "Note", Value = note }, new ConnectorColumnValue { ColumnName = "Version", Value = 4m } },
                ExpectedVersion = new ConnectorColumnValue { ColumnName = "Version", Value = 3m },
            };

            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(() => _h.Connector.UpdateAsync(Command("同時" + i)))));

            Assert.That(results.Count(e => e.IsUpdated), Is.EqualTo(1));
            var winner = "同時" + Array.FindIndex(results, e => e.IsUpdated);
            var row = _h.Mock.GetRow("Orders", 1003)!;
            Assert.That((row["Note"], row["Version"]), Is.EqualTo((winner, 4m)));
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task 版が空の楽観ロックは列が空の行だけを更新する()
        {
            //版を空にしておく (条件の無い更新)
            Assert.That((await _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Orders",
                Key = new() { new ConnectorColumnValue { ColumnName = "OrderID", Value = 1004m } },
                Values = new() { new ConnectorColumnValue { ColumnName = "Version", Value = null } },
            })).IsUpdated, Is.True);
            static ConnectorUpdateCommand Command(object? expected) => new()
            {
                TableName = "Orders",
                Key = new() { new ConnectorColumnValue { ColumnName = "OrderID", Value = 1004m } },
                Values = new() { new ConnectorColumnValue { ColumnName = "Note", Value = "版が空" } },
                ExpectedVersion = new ConnectorColumnValue { ColumnName = "Version", Value = expected },
            };

            //版が空の行に「版 = 1」は合わない
            Assert.That((await _h.Connector.UpdateAsync(Command(1m))).IsUpdated, Is.False);
            Assert.That(_h.Mock.GetRow("Orders", 1004)!["Note"], Is.Null);
            //「版が空」は合う
            Assert.That((await _h.Connector.UpdateAsync(Command(null))).IsUpdated, Is.True);
            Assert.That(_h.Mock.GetRow("Orders", 1004)!["Note"], Is.EqualTo("版が空"));
            Assert.That(_h.WriteRequests.Last().Query["$filter"], Is.EqualTo("(\"OrderID\" eq 1004) and (\"Version\" eq null)"));
            //版のある行に「版が空」は合わない
            Assert.That((await _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Orders",
                Key = new() { new ConnectorColumnValue { ColumnName = "OrderID", Value = 1003m } },
                Values = new() { new ConnectorColumnValue { ColumnName = "Note", Value = "x" } },
                ExpectedVersion = new ConnectorColumnValue { ColumnName = "Version", Value = null },
            })).IsUpdated, Is.False);
            Assert.That(_h.Mock.GetRow("Orders", 1003)!["Note"], Is.EqualTo("午前中に配送"));
        }

        [Test]
        public async Task 論理削除は削除の印を書いて一覧から消える()
        {
            var result = await DeleteAsync("OrderSoft", "1002");

            AssertSucceeded(result);
            Assert.That(_h.Mock.GetRow("Orders", 1002)!["Deleted"], Is.EqualTo(1m));
            //キーと「削除済みでない」を $filter に書いた PATCH {表} 1 回
            var patch = _h.WriteRequests.Single();
            Assert.That((patch.Method, patch.Segments[1]), Is.EqualTo(("PATCH", "Orders")));
            Assert.That(patch.Query["$filter"], Does.StartWith("(\"OrderID\" eq 1002) and "));
            Assert.That(patch.IfMatch, Is.Null);
            Assert.That(BodyText(patch), Is.EqualTo(new Dictionary<string, string> { ["Deleted"] = "\"1\"" }));
            Assert.That(await DetailAsync("OrderSoft", "1002"), Is.Null);
            //論理削除済みの行の削除は条件に合わず 0 件で失敗 (行は変わらない)
            _h.Mock.ClearRequests();
            var before = _h.Mock.GetRow("Orders", 1006)!;
            Assert.That((await DeleteAsync("OrderSoft", "1006")).ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests.Single().Segments[1], Is.EqualTo("Orders"));
            Assert.That(_h.Mock.GetRow("Orders", 1006), Is.EqualTo(before));
        }

        [Test]
        public async Task 論理削除済みの行の更新は0件で失敗し行は変わらない()
        {
            var result = await UpdateAsync("OrderSoft", "1006", e => e.Fields["Note"] = new TextFieldData { Value = "削除済みに書く" });

            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests.Single().Query["$filter"], Does.StartWith("(\"OrderID\" eq 1006) and "));
            Assert.That(_h.Mock.GetRow("Orders", 1006)!["Note"], Is.Null);
        }

        // ---------------------------------------------------------------- 計算フィールド

        [Test]
        public async Task 計算フィールドを含むモジュールは読めて書きには含まれない()
        {
            var created = await AddAsync("OrderCalc", e =>
            {
                e.Fields["CustomerID"] = new TextFieldData { Value = "C-001" };
                e.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 1, 1) };
                e.Fields["Amount"] = new NumberFieldData { Value = 1000 };
                e.Fields["AmountWithTax"] = new NumberFieldData { Value = null };
            });
            AssertSucceeded(created);
            Assert.That(BodyText(_h.WriteRequests.Single()).Keys, Does.Not.Contain("AmountWithTax"));
            Assert.That(Field<NumberFieldData>((await DetailAsync("OrderCalc", created.DestinationId))!, "AmountWithTax")!.Value, Is.EqualTo(1100m));

            _h.Mock.ClearRequests();
            AssertSucceeded(await UpdateAsync("OrderCalc", created.DestinationId, e => e.Fields["Amount"] = new NumberFieldData { Value = 2000 }));
            Assert.That(BodyText(_h.WriteRequests.Single()), Is.EqualTo(new Dictionary<string, string> { ["Amount"] = "\"2000\"" }));
            Assert.That(_h.Mock.GetRow("Orders", decimal.Parse(created.DestinationId))!["AmountWithTax"], Is.EqualTo(2200m));
        }

        [Test]
        public async Task 計算フィールドに値を書こうとすると送らずにエラー()
        {
            var created = await AddAsync("OrderCalc", e =>
            {
                e.Fields["CustomerID"] = new TextFieldData { Value = "C-001" };
                e.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 1, 1) };
                e.Fields["AmountWithTax"] = new NumberFieldData { Value = 5 };
            });
            var updated = await UpdateAsync("OrderCalc", "1001", e => e.Fields["AmountWithTax"] = new NumberFieldData { Value = 5 });

            Assert.That(created.ExceptionMessage, Does.Contain("read-only"));
            Assert.That(updated.ExceptionMessage, Does.Contain("read-only"));
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(25));
        }

        // ---------------------------------------------------------------- FileMaker の検証のエラー

        [Test]
        public async Task 必須違反はFileMakerExceptionで上がり行は作られない()
        {
            var result = await AddAsync("Order", e => e.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 1, 1) });

            var ex = FindFileMakerException(result.Exception);
            Assert.That(ex, Is.Not.Null, result.ExceptionMessage);
            Assert.That((ex!.Kind, ex.StatusCode, ex.ErrorCode), Is.EqualTo((FileMakerErrorKind.InvalidRequest, (HttpStatusCode?)HttpStatusCode.BadRequest, "509")));
            Assert.That(result.ExceptionMessage, Does.Contain("CustomerID"));
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(25));
        }

        [Test]
        public async Task 必須の項目を空欄にする更新は型の不一致8309で上がり値は変わらない()
        {
            var result = await UpdateAsync("Customer", "C-001", e => e.Fields["CompanyName"] = new TextFieldData { Value = null });

            //実物 26.0.3 は更新で必須の列を空にすると 509 でなく 8309 "Incompatible types in assignment." (作成で必須の列が無いときだけ 509)。どの列かは文言に出ない (既知の制限)
            var ex = FindFileMakerException(result.Exception);
            Assert.That(ex?.ErrorCode, Is.EqualTo("8309"), result.ExceptionMessage);
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!["会社名"], Is.EqualTo("株式会社アルファ商事"));
        }

        [Test]
        public async Task 一意違反はFileMakerExceptionで上がる()
        {
            var created = await AddAsync("Staff", e =>
            {
                e.Fields["Id"] = new IdFieldData { Value = "S-07" };
                e.Fields["Name"] = new TextFieldData { Value = "重複 太郎" };
                e.Fields["Email"] = new TextFieldData { Value = "taro.yamada@example.com" };
            });
            var updated = await UpdateAsync("Staff", "S-06", e => e.Fields["Email"] = new TextFieldData { Value = "hanako.sato@example.com" });

            Assert.That(FindFileMakerException(created.Exception)?.ErrorCode, Is.EqualTo("504"), created.ExceptionMessage);
            Assert.That(FindFileMakerException(updated.Exception)?.ErrorCode, Is.EqualTo("504"), updated.ExceptionMessage);
            Assert.That(_h.Mock.GetRow("Staff", "S-07"), Is.Null);
            Assert.That(_h.Mock.GetRow("Staff", "S-06")!["Email"], Is.Null);
        }

        [Test]
        public async Task 重なったキーの作成はFileMakerExceptionで上がる()
        {
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = "C-001" };
            data.Fields["CompanyName"] = new TextFieldData { Value = "重複" };

            var result = (await SubmitAsync(new ModuleSubmitData { ModuleName = "Customer", Id = "C-001", Add = new() { data } })).Single();

            Assert.That(FindFileMakerException(result.Exception)?.ErrorCode, Is.EqualTo("504"), result.ExceptionMessage);
        }

        // ---------------------------------------------------------------- 一括追加

        //本体の一括 INSERT の経路 (取り込みなど。NoTemporaryIdResolution の申告と BulkAddThreshold で切り替わる)
        async Task<ModuleSubmitResult> BulkAddAsync(string module, List<ModuleData> adds)
        {
            var previous = ModuleDataIO.BulkAddThreshold;
            ModuleDataIO.BulkAddThreshold = 2;
            try
            {
                return (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = "x", Add = adds, NoTemporaryIdResolution = true } })).Single();
            }
            finally
            {
                ModuleDataIO.BulkAddThreshold = previous;
            }
        }

        Task<ModuleSubmitResult> BulkAddOrdersAsync(params string?[] customers)
            => BulkAddAsync("Order", customers.Select((customer, i) =>
            {
                var data = new ModuleData { Name = "Order" };
                data.Fields["Id"] = IdFieldData.NewId();
                if (customer != null) data.Fields["Customer"] = new LinkFieldData { Value = customer };
                data.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 12, i + 1) };
                data.Fields["Note"] = new TextFieldData { Value = $"一括 {i}" };
                return data;
            }).ToList());

        Task<ModuleSubmitResult> BulkAddCustomersAsync(params string[] keys)
            => BulkAddAsync("Customer", keys.Select(key =>
            {
                var data = new ModuleData { Name = "Customer" };
                data.Fields["Id"] = new IdFieldData { Value = key };
                data.Fields["CompanyName"] = new TextFieldData { Value = "一括 " + key };
                return data;
            }).ToList());

        [Test]
        public async Task 一括追加は1件ずつPOSTして全部作る()
        {
            var result = await BulkAddOrdersAsync("C-001", "C-002", "C-003");

            AssertSucceeded(result);
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "POST", "POST", "POST" }));
            var added = _h.Rows("Orders").Skip(25).ToList();
            Assert.That(added.Select(e => KeyText(e["OrderID"])), Is.EqualTo(new[] { "1026", "1027", "1028" }));
            Assert.That(added.Select(e => e["CustomerID"]), Is.EqualTo(new[] { "C-001", "C-002", "C-003" }));
            Assert.That(added.Select(e => e["Note"]), Is.EqualTo(new[] { "一括 0", "一括 1", "一括 2" }));
        }

        [Test]
        public async Task 一括追加の途中で失敗したら作れたレコードが結果に載り作れた行は残る()
        {
            //2 行目のキーが重なる
            var result = await BulkAddCustomersAsync("C-201", "C-001", "C-202");

            //作成済みのレコードは本体が結果に載せる (利用者向けの文言はホストが作る)
            Assert.That(result.UnrevertedRecords.Select(e => (e.ModuleName, e.Id, e.Kind)), Is.EqualTo(new[] { ("Customer", "C-201", ChangedRecordKind.Add) }));
            Assert.That(FindFileMakerException(result.Exception)?.ErrorCode, Is.EqualTo("504"));
            //FileMaker への書き込みはロールバックで戻らない・失敗のあとは送らない
            Assert.That(_h.Rows("Customers").Skip(20).Select(e => e["CustomerID"]), Is.EqualTo(new[] { "C-201" }));
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(2));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!["会社名"], Is.EqualTo("株式会社アルファ商事"));
        }

        [Test]
        public async Task 列の揃わない行の一括追加も失敗より前の行は残る()
        {
            //2 行目だけ必須の CustomerID が無い
            var result = await BulkAddOrdersAsync("C-001", null, "C-003");

            Assert.That(FindFileMakerException(result.Exception)?.ErrorCode, Is.EqualTo("509"), result.ExceptionMessage);
            Assert.That(_h.Rows("Orders").Skip(25).Select(e => KeyText(e["OrderID"])), Is.EqualTo(new[] { "1026" }));
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(2));
        }

        // ---------------------------------------------------------------- 障害

        [Test]
        public async Task 作成のあとの5xxは結果不明で行はできている()
        {
            _h.Mock.FailAfterWrite(500, method: "POST");

            var result = await AddAsync("Order", e =>
            {
                e.Fields["Customer"] = new LinkFieldData { Value = "C-001" };
                e.Fields["OrderDate"] = new DateFieldData { Value = new DateOnly(2026, 1, 1) };
            });

            Assert.That(FindFileMakerException(result.Exception)?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(26));
            //書き込みはやり直さない
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 更新のあとに接続が切れたら結果不明()
        {
            _h.Mock.DisconnectAfterWrite(method: "PATCH");

            var result = await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "切断" });

            Assert.That(FindFileMakerException(result.Exception)?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.Mock.GetRow("Orders", 1001)!["Note"], Is.EqualTo("切断"));
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 削除のあとに接続が切れたら結果不明()
        {
            _h.Mock.DisconnectAfterWrite(method: "DELETE");

            var result = await DeleteAsync("Order", "1001");

            Assert.That(FindFileMakerException(result.Exception)?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.Mock.GetRow("Orders", 1001), Is.Null);
        }

        [Test]
        public async Task 書き込みのタイムアウトは結果不明でやり直さない()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.TimeoutSeconds = 1);
            _h.Mock.DelayNext(TimeSpan.FromSeconds(3), 1, "PATCH");

            var result = await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "遅延" });

            Assert.That(FindFileMakerException(result.Exception)?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 読み出しの一時的な503はやり直して成功する()
        {
            //$metadata を先に読ませておく
            await _h.Connection.GetTableDefinitionsAsync();
            _h.Mock.FailNext(503, 2, "GET");

            var items = (await _h.IO.GetListAsync(new SearchCondition("Customer"), 0)).Items;

            Assert.That(items, Has.Count.EqualTo(20));
            Assert.That(_h.ListRequests("Customers"), Has.Count.EqualTo(3));
            Assert.That(_h.Delays, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task 読み出しで接続が切れたらやり直して成功する()
        {
            await _h.Connection.GetTableDefinitionsAsync();
            _h.Mock.DisconnectNext(1, "GET");

            var item = (await _h.IO.GetListAsync(new SearchCondition("Order") { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = "1001" }) }, 0)).Items.Single();

            Assert.That(Id(item), Is.EqualTo("1001"));
            Assert.That(_h.Delays, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 読み出しの503が続けば4回で諦める()
        {
            await _h.Connection.GetTableDefinitionsAsync();
            _h.Mock.FailNext(503, 10, "GET");

            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Customer"), 0));

            Assert.That(ex!.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(_h.ListRequests("Customers"), Has.Count.EqualTo(4));
        }

        [Test]
        public async Task 書き込みの503はやり直さない()
        {
            _h.Mock.FailNext(503, 1, "PATCH");

            var result = await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "x" });

            //5xx は実行されたか分からない (モックは実行していない)
            Assert.That(FindFileMakerException(result.Exception)?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
            Assert.That(_h.Mock.GetRow("Orders", 1001)!["Note"], Is.Null);
        }

        [Test]
        public async Task 認証に失敗したらAuthentication()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.Password = "wrong-password");

            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Customer"), 0));

            Assert.That((ex!.Kind, ex.StatusCode, ex.ErrorCode), Is.EqualTo((FileMakerErrorKind.Authentication, (HttpStatusCode?)HttpStatusCode.Unauthorized, "212")));
            Assert.That(ex.Message, Does.Not.Contain("wrong-password"));
            //認証の失敗はやり直さない
            Assert.That(_h.Mock.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ファイル名の誤りはNotFound()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.Database = "NoSuchFile");

            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Customer"), 0));

            Assert.That((ex!.Kind, ex.ErrorCode), Is.EqualTo((FileMakerErrorKind.NotFound, "802")));
        }

        [Test]
        public async Task ODataで公開されていない表はNotFound()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                var m = new Codeer.LowCode.Blazor.Repository.Design.ModuleDesign { Name = "Missing", DataSourceName = TestConnections.DataSourceName, DbTable = "Invoices" };
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.IdFieldDesign { Name = "Id", DbColumn = "InvoiceID" });
                ((IEditableModuleDesign)d.Modules).Add(m);
            });

            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Missing"), 0));

            Assert.That(ex!.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
            Assert.That(_h.DataRequests, Is.Empty);
        }
    }
}
