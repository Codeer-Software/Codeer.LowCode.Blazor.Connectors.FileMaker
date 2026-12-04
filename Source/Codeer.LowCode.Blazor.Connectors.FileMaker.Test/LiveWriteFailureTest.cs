using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Data;
using System.Net;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、書き込みの失敗 (入力値の制限・一意・重複する主キー) の形を確かめる。
    /// 表 Validations (入力値の制限の種類ごとの列。どれも「常時」・上書き不可) は一意の列 UniqueText が主キーと一緒に $metadata の Key に入る (複合キー) ので、
    /// コネクターの書き込み (InsertAsync / UpdateAsync) は表を読み取り専用として断る。そのため接続の作成と条件つきの更新を直接呼ぶ。
    /// 期待は実物 26.0.3 で確かめたコード (モックも同じ。範囲と計算式の制限はモックに無い): 失敗は HTTP 400 の FileMakerException (種類 InvalidRequest)・
    /// 範囲 503・一意 504 (主キーの重複も)・値一覧の外 506・計算式 507・作成で必須の列が無い 509・最大文字数 511・数字の列に数字でない文字 8309。
    /// 更新で必須の列を空 (null・長さ 0 の文字) にすると 509 でなく 8309 "Incompatible types in assignment." (どの列かが文言に出ない = 既知の制限)。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveWriteFailureTest
    {
        LiveSchema _live = null!;
        int _serial;

        [OneTimeSetUp]
        public void Start() => _live = LiveSchema.Start();

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_live != null) await _live.DisposeAsync();
        }

        string NewId() => $"CLBV{_live.Run}-{Interlocked.Increment(ref _serial)}";

        //入力値の制限をすべて満たす行
        Dictionary<string, object?> Valid(string id) => new()
        {
            ["ValidationID"] = id, ["Required"] = "必須の値", ["UniqueText"] = id + "-u", ["RangeNumber"] = 50m, ["MaxLength"] = "abcde",
            ["Calculated"] = "Aで始まる", ["NumberOnly"] = 1m, ["Kubun"] = "C & D",
        };

        void TrackValidation(string id) => _live.TrackPath("Validations?$filter=" + Uri.EscapeDataString($"ValidationID eq {LiveSchema.Text(id)}"));

        async Task<FileMakerException?> CreateAsync(Dictionary<string, object?> values)
        {
            var id = (string)values["ValidationID"]!;
            try
            {
                await _live.Connection.CreateAsync("Validations", Encoding.UTF8.GetBytes(LiveSchema.ToJson(values)));
                TrackValidation(id);
                return null;
            }
            catch (FileMakerException e)
            {
                //作られていないはずだが、念のため消す対象にする
                TrackValidation(id);
                return e;
            }
        }

        static void LogFailure(string title, FileMakerException? e)
            => LiveEnv.Log(e == null ? $"{title}: 成功 (例外なし)" : $"{title}: {e.Kind} HTTP {(int?)e.StatusCode} FileMaker {e.ErrorCode} / {e.Message}");

        [Test]
        public async Task 制限をすべて満たす行は作れる()
        {
            var e = await CreateAsync(Valid(NewId()));
            LogFailure("制限を満たす行", e);
            Assert.That(e, Is.Null);
        }

        [Test]
        public async Task コネクターは一意の列が複合キーになった表に書かない()
        {
            var definition = await _live.Connector.GetDefinitionAsync("Validations");
            LiveEnv.Log($"Validations のキー: {string.Join(",", definition.KeyColumns)} / 書ける: {definition.IsWritable}");
            var ex = Assert.ThrowsAsync<FileMakerException>(() => _live.Connector.InsertAsync(new ConnectorInsertCommand
            {
                TableName = "Validations",
                KeyColumnNames = new() { "ValidationID" },
                Values = new() { new() { ColumnName = "ValidationID", Value = NewId() } },
            }));
            LogFailure("コネクターの作成", ex);
            Assert.That(ex!.Kind, Is.EqualTo(FileMakerErrorKind.NotSupported));
        }

        //(列, 違反する値, 作成のときの FileMaker コード, 更新のときの FileMaker コード) = 実物 26.0.3 で確かめた値
        static IEnumerable<TestCaseData> Violations()
        {
            //更新で必須の列を空にすると 8309 (既知の制限。作成で列が無いときだけ 509)
            yield return new TestCaseData("Required", null, "509", "8309").SetArgDisplayNames("空欄不可を空で");
            yield return new TestCaseData("Required", "", "509", "8309").SetArgDisplayNames("空欄不可を長さ 0 の文字で");
            yield return new TestCaseData("RangeNumber", 101m, "503", "503").SetArgDisplayNames("範囲 1〜100 に 101");
            yield return new TestCaseData("RangeNumber", 0m, "503", "503").SetArgDisplayNames("範囲 1〜100 に 0");
            yield return new TestCaseData("MaxLength", "abcdef", "511", "511").SetArgDisplayNames("最大 5 文字に 6 文字");
            yield return new TestCaseData("MaxLength", "あいうえおか", "511", "511").SetArgDisplayNames("最大 5 文字に日本語 6 文字");
            yield return new TestCaseData("Calculated", "Bで始まる", "507", "507").SetArgDisplayNames("計算式 (カスタムメッセージ) に合わない");
            yield return new TestCaseData("NumberOnly", "abc", "8309", "8309").SetArgDisplayNames("数字のみに文字");
            yield return new TestCaseData("Kubun", "Z", "506", "506").SetArgDisplayNames("値一覧の外");
            yield return new TestCaseData("Kubun", "c & d", "506", "506").SetArgDisplayNames("値一覧の大文字小文字違い");
        }

        [TestCaseSource(nameof(Violations))]
        public async Task 作成で入力値の制限に違反(string column, object? value, string createCode, string updateCode)
        {
            var values = Valid(NewId());
            if (value == null) values.Remove(column);
            else values[column] = value;
            var e = await CreateAsync(values);
            LogFailure($"作成 {column}={value ?? "(送らない)"}", e);
            Assert.That(e, Is.Not.Null, "作成が通ってしまった");
            Assert.Multiple(() =>
            {
                Assert.That(e!.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
                Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(e.ErrorCode, Is.EqualTo(createCode), "FileMaker のコード");
            });
        }

        [TestCaseSource(nameof(Violations))]
        public async Task 更新で入力値の制限に違反(string column, object? value, string createCode, string updateCode)
        {
            var id = NewId();
            Assert.That(await CreateAsync(Valid(id)), Is.Null);
            //空欄不可を「送らない」は更新では null を送る
            var body = Encoding.UTF8.GetBytes(LiveSchema.ToJson(new Dictionary<string, object?> { [column] = value }));
            FileMakerException? e = null;
            int? affected = null;
            try
            {
                affected = await _live.Connection.UpdateWhereAsync("Validations", $"ValidationID eq {LiveSchema.Text(id)}", body);
            }
            catch (FileMakerException ex)
            {
                e = ex;
            }
            LogFailure($"条件つきの更新 {column}={value ?? "null"} (affected_rows {affected})", e);
            var row = await _live.SendAsync(HttpMethod.Get, "Validations?$filter=" + Uri.EscapeDataString($"ValidationID eq {LiveSchema.Text(id)}"));
            Assert.That(e, Is.Not.Null, "更新が通ってしまった");
            Assert.Multiple(() =>
            {
                Assert.That(e!.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
                Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(e.ErrorCode, Is.EqualTo(updateCode), "FileMaker のコード");
            });
        }

        [Test]
        public async Task 一意の列の重複()
        {
            var first = Valid(NewId());
            Assert.That(await CreateAsync(first), Is.Null);
            var second = Valid(NewId());
            second["UniqueText"] = first["UniqueText"];
            var created = await CreateAsync(second);
            LogFailure("作成で一意の重複", created);

            var third = Valid(NewId());
            Assert.That(await CreateAsync(third), Is.Null);
            FileMakerException? updated = null;
            try
            {
                await _live.Connection.UpdateWhereAsync("Validations", $"ValidationID eq {LiveSchema.Text((string)third["ValidationID"]!)}",
                    Encoding.UTF8.GetBytes(LiveSchema.ToJson(new Dictionary<string, object?> { ["UniqueText"] = first["UniqueText"] })));
            }
            catch (FileMakerException e)
            {
                updated = e;
            }
            LogFailure("更新で一意の重複", updated);
            Assert.Multiple(() =>
            {
                Assert.That((created?.Kind, created?.ErrorCode), Is.EqualTo(((FileMakerErrorKind?)FileMakerErrorKind.InvalidRequest, "504")), "作成");
                Assert.That((updated?.Kind, updated?.ErrorCode), Is.EqualTo(((FileMakerErrorKind?)FileMakerErrorKind.InvalidRequest, "504")), "更新");
            });
        }

        // ---------------------------------------------------------------- 既存の表 (Customers) で、コネクターと本体の保存

        async Task<string> NewCustomerAsync()
        {
            var id = NewId();
            await _live.SeedAsync("Customers", LiveSchema.Text(id), new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = "失敗の形 " + _live.Run });
            return id;
        }

        [Test]
        public async Task 重複する主キーの作成()
        {
            var id = await NewCustomerAsync();
            var ex = Assert.ThrowsAsync<FileMakerException>(() => _live.Connector.InsertAsync(new ConnectorInsertCommand
            {
                TableName = "Customers",
                KeyColumnNames = new() { "CustomerID" },
                Values = new() { new() { ColumnName = "CustomerID", Value = id }, new() { ColumnName = "会社名", Value = "重複" } },
            }));
            LogFailure("コネクターで重複する主キーを作成", ex);

            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["CompanyName"] = new TextFieldData { Value = "重複" };
            var result = (await _live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = id, Add = new() { data } } })).Single();
            LiveEnv.Log("本体の保存の ExceptionMessage: " + result.ExceptionMessage);
            Assert.Multiple(() =>
            {
                Assert.That((ex!.Kind, ex.ErrorCode), Is.EqualTo((FileMakerErrorKind.InvalidRequest, "504")));
                Assert.That(result.ExceptionMessage, Is.Not.Null.And.Not.Empty);
            });
        }

        //既知の制限: 更新で必須の列を空にすると、実物は 509 でなく 8309 "Incompatible types in assignment." を返す (どの列かが文言に出ない)。
        //作成で必須の列が無いときは 509。コネクターは実物の応答をそのまま例外にする (列を推し量って文言を作らない)
        [Test]
        public async Task 既知の制限_本体の保存で必須の列を空にする更新は8309で作成は509()
        {
            var id = await NewCustomerAsync();
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["CompanyName"] = new TextFieldData { Value = null };
            var result = (await _live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = id, Update = new() { data } } })).Single();
            LiveEnv.Log("更新 (会社名を空) の ExceptionMessage: " + result.ExceptionMessage);

            var added = new ModuleData { Name = "Customer" };
            var newId = NewId();
            added.Fields["Id"] = new IdFieldData { Value = newId };
            added.Fields["Prefecture"] = new TextFieldData { Value = "東京都" };
            var addResult = (await _live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = newId, Add = new() { added } } })).Single();
            if (string.IsNullOrEmpty(addResult.ExceptionMessage)) _live.Track("Customers", LiveSchema.Text(newId));
            LiveEnv.Log("作成 (会社名なし) の ExceptionMessage: " + addResult.ExceptionMessage);

            _live.DumpRequests("必須の列");
            Assert.Multiple(() =>
            {
                Assert.That(result.ExceptionMessage, Does.Contain("8309").And.Contain("Incompatible types in assignment"), "更新 (実物も モックも 8309)");
                Assert.That(addResult.ExceptionMessage, Does.Contain("509"), "作成 (実物も モックも 509)");
            });
        }

        [Test]
        public async Task 本体の保存で値一覧の外の値()
        {
            var id = await NewCustomerAsync();
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Status"] = new TextFieldData { Value = "CLB-invalid" };
            var result = (await _live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = id, Update = new() { data } } })).Single();
            LiveEnv.Log("値一覧の外の ExceptionMessage: " + result.ExceptionMessage);
            _live.DumpRequests("値一覧の外");
            Assert.That(result.ExceptionMessage, Does.Contain("506"));
        }
    }
}
