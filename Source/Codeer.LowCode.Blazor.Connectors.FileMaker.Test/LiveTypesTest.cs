using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、数字・日付・時刻・タイムスタンプ・真偽 (数字の 1 / 0) の細部と ROWMODID の楽観ロックを確かめる。
    /// 実物とモックに同じ行を入れ、本体の ModuleDataIO から同じ操作をして結果を突き合わせる (期待 = モック)。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveTypesTest
    {
        LiveDataset _set = null!;

        [OneTimeSetUp]
        public async Task Start() => _set = await LiveDataset.StartAsync();

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_set != null) await _set.DisposeAsync();
        }

        LiveSchema Live => _set.Live;

        async Task<(List<string> Live, List<string> Mock)> BothAsync(string module, MatchConditionBase? condition, string[] fields, params SortCondition[] sorts)
        {
            async Task<List<string>> Read(ModuleDataIO io)
            {
                var search = new SearchCondition(module) { Condition = _set.And(module, condition == null ? Array.Empty<MatchConditionBase>() : new[] { condition }) };
                search.SortConditions.AddRange(sorts);
                return LiveCompare.Rows((await io.GetListAsync(search, 0)).Items, fields);
            }
            var live = await Read(Live.IO);
            var mock = await Read(_set.Mock.IO);
            LiveEnv.Log("実物: " + string.Join(" / ", live));
            LiveEnv.Log("モック: " + string.Join(" / ", mock));
            return (live, mock);
        }

        static FieldValueMatchCondition M(string variable, MatchComparison comparison, object? value) => Match(variable, comparison, MultiTypeValue.Create(value));

        async Task<ModuleData> RowAsync(string module, string id)
            => (await Live.IO.GetListAsync(new SearchCondition(module) { Condition = M("Id.Value", MatchComparison.Equal, id) }, 0)).Items.Single();

        async Task UpdateCustomerAsync(string id, string field, FieldDataBase data)
        {
            var d = new ModuleData { Name = "Customer" };
            d.Fields["Id"] = new IdFieldData { Value = id };
            d.Fields[field] = data;
            var result = (await Live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = id, Update = new() { d } } })).Single();
            Assert.That(result.ExceptionMessage, Is.Null.Or.Empty, result.ExceptionMessage);
        }

        // ---------------------------------------------------------------- 数字

        //実物 26.0.3 は JSON の数値の本文の、整数でない値を有効数字 6 桁に丸めて保存する (1234567.5 → 1234570)。
        //Content-Type: application/json;IEEE754Compatible=true で数値を文字 ("1234567.5") にして送ると丸めずに保存する。読み出し・条件のリテラルは丸めない
        [TestCase("-12.345")]
        [TestCase("1234567.5")]
        [TestCase("-0.0000000001")]
        [TestCase("123456789012345")]
        [TestCase("-999999999999999")]
        [TestCase("0.1234567890")]
        [TestCase("12345.1234567890")]
        [TestCase("0")]
        public async Task 数字の往復と一致の条件(string text)
        {
            var value = decimal.Parse(text, CultureInfo.InvariantCulture);
            var id = _set.Customers[5];
            await UpdateCustomerAsync(id, "CreditLimit", new NumberFieldData { Value = value });

            var raw = await Live.SendAsync(HttpMethod.Get, $"Customers({LiveSchema.Text(id)})?$select=CreditLimit");
            using (var json = JsonDocument.Parse(raw.Body))
            {
                var element = json.RootElement.TryGetProperty("value", out var array) ? array[0].GetProperty("CreditLimit") : json.RootElement.GetProperty("CreditLimit");
                LiveEnv.Log($"FileMaker の応答の値: {element.ValueKind} {element.GetRawText()}");
            }
            var read = Field<NumberFieldData>(await RowAsync("Customer", id), "CreditLimit")!.Value;
            Assert.That(read, Is.EqualTo(value));
            var found = (await Live.IO.GetListAsync(new SearchCondition("Customer") { Condition = _set.And("Customer", M("CreditLimit.Value", MatchComparison.Equal, value)) }, 0)).Items.Select(Id);
            //同じ値の行がほかにもありうる (データの組の C1 = -12.345・C2 = 15 桁・C4 = 0) ので、書いた行が入ることを見る
            Assert.That(found, Does.Contain(id));
        }

        [Test]
        public void 数字の列に文字を書くとコネクターは送らずに断る()
        {
            Live.Recorder.Clear();
            var ex = Assert.ThrowsAsync<FileMakerException>(() => Live.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers",
                Key = new() { new() { ColumnName = "CustomerID", Value = _set.Customers[3] } },
                Values = new() { new() { ColumnName = "CreditLimit", Value = "abc" } },
            }));
            LiveEnv.Log($"コネクターの例外: {ex!.Kind} {ex.Message}");
            Assert.That(Live.Recorder.Entries.Where(e => e.StartsWith("PATCH")), Is.Empty);
        }

        [Test]
        public async Task 数字の列に文字をODataで直接書いたときの応答()
        {
            //実物 26.0.3 もモックも、IEEE754Compatible の無い本文の文字は数字の列に 400 / 8309 で断る。念のため、入った値をコネクターで読んだときも記録する
            var id = _set.Customers[3];
            try
            {
                var text = await Live.SendAsync(HttpMethod.Patch, $"Customers({LiveSchema.Text(id)})", "{\"CreditLimit\":\"abc\"}", edit: r => r.Headers.TryAddWithoutValidation("If-Match", "*"));
                var numeric = await Live.SendAsync(HttpMethod.Patch, $"Customers({LiveSchema.Text(id)})", "{\"CreditLimit\":\"12.5\"}", edit: r => r.Headers.TryAddWithoutValidation("If-Match", "*"));
                var afterNumeric = await Live.SendAsync(HttpMethod.Get, $"Customers({LiveSchema.Text(id)})?$select=CreditLimit");
                Assert.Multiple(() =>
                {
                    Assert.That((text.Status, text.Code), Is.EqualTo((400, "8309")), "文字 'abc' (実物もモックも 400 / 8309)");
                    //IEEE754Compatible の無い本文では数字の文字も 8309 (付ければ受け付ける = コネクターはいつも付ける)
                    Assert.That((numeric.Status, numeric.Code), Is.EqualTo((400, "8309")), "数字の文字 '12.5' (IEEE754Compatible なし)");
                });
            }
            finally
            {
                //文字が入っていたら、コネクターで読んだときの動きを記録してから空に戻す
                await Live.SendAsync(HttpMethod.Patch, $"Customers({LiveSchema.Text(id)})", "{\"CreditLimit\":\"abc\"}", edit: r => r.Headers.TryAddWithoutValidation("If-Match", "*"));
                await Live.SendAsync(HttpMethod.Get, $"Customers({LiveSchema.Text(id)})?$select=CreditLimit");
                try
                {
                    var row = await RowAsync("Customer", id);
                    LiveEnv.Log("文字の入った数字の列をコネクターで読んだ値: " + LiveCompare.Format(Field<NumberFieldData>(row, "CreditLimit")?.Value));
                }
                catch (Exception e)
                {
                    LiveEnv.Log($"文字の入った数字の列をコネクターで読むと例外: {e.GetType().Name} {e.Message}");
                }
                try
                {
                    var filtered = await Live.IO.GetListAsync(new SearchCondition("Customer") { Condition = _set.And("Customer", M("CreditLimit.Value", MatchComparison.GreaterThan, 0m)) }, 0);
                    LiveEnv.Log("CreditLimit > 0 の行: " + string.Join(",", filtered.Items.Select(Id)));
                }
                catch (Exception e)
                {
                    LiveEnv.Log($"CreditLimit > 0 の検索で例外: {e.GetType().Name} {e.Message}");
                }
                var reset = await Live.SendAsync(HttpMethod.Patch, $"Customers({LiveSchema.Text(id)})", "{\"CreditLimit\":0}", edit: r => r.Headers.TryAddWithoutValidation("If-Match", "*"));
                Assert.That(reset.Status, Is.EqualTo(200), "元の値 (0) に戻す");
            }
        }

        // ---------------------------------------------------------------- 日付・時刻・タイムスタンプの比較

        static IEnumerable<TestCaseData> Comparisons()
        {
            var all = new[] { MatchComparison.Equal, MatchComparison.NotEqual, MatchComparison.LessThan, MatchComparison.LessThanOrEqual, MatchComparison.GreaterThan, MatchComparison.GreaterThanOrEqual };
            foreach (var c in all)
            {
                yield return new TestCaseData("Order", "OrderDate.Value", c, new DateOnly(2026, 1, 15)).SetArgDisplayNames("Order 日付", c.ToString(), "2026-01-15");
                yield return new TestCaseData("Order", "OrderDate.Value", c, new DateTime(2026, 1, 15, 10, 0, 0)).SetArgDisplayNames("Order 日付", c.ToString(), "日時 2026-01-15T10:00");
                yield return new TestCaseData("Product", "ReleaseDate.Value", c, new DateOnly(2026, 1, 1)).SetArgDisplayNames("Product 日付 (空あり)", c.ToString(), "2026-01-01");
                yield return new TestCaseData("OrderLine", "ReceivedTime.Value", c, new TimeOnly(12, 30, 15)).SetArgDisplayNames("OrderLine 時刻 (空あり)", c.ToString(), "12:30:15");
                yield return new TestCaseData("Customer", "LastUpdated.Value", c, new DateTime(2026, 1, 15, 9, 30, 0)).SetArgDisplayNames("Customer タイムスタンプ (空あり)", c.ToString(), "2026-01-15T09:30");
                yield return new TestCaseData("Customer", "LastUpdated.Value", c, new DateOnly(2026, 1, 15)).SetArgDisplayNames("Customer タイムスタンプ (空あり)", c.ToString(), "日付 2026-01-15");
            }
        }

        [TestCaseSource(nameof(Comparisons))]
        public async Task 日付と時刻とタイムスタンプの比較(string module, string variable, MatchComparison comparison, object value)
        {
            var (live, mock) = await BothAsync(module, M(variable, comparison, value), new[] { "Id", variable.Replace(".Value", "") });
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase("Product", "ReleaseDate.Value", false)]
        [TestCase("Product", "ReleaseDate.Value", true)]
        [TestCase("Order", "OrderDate.Value", false)]
        [TestCase("Order", "OrderDate.Value", true)]
        [TestCase("OrderLine", "ReceivedTime.Value", false)]
        [TestCase("OrderLine", "ReceivedTime.Value", true)]
        [TestCase("Customer", "LastUpdated.Value", false)]
        [TestCase("Customer", "LastUpdated.Value", true)]
        public async Task 日付と時刻とタイムスタンプの並び(string module, string variable, bool descending)
        {
            var (live, mock) = await BothAsync(module, null, new[] { "Id", variable.Replace(".Value", "") },
                new SortCondition { Variable = variable, IsDescending = descending }, new SortCondition { Variable = "Id.Value" });
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase("Order", "OrderDate.Value", MatchComparison.In)]
        [TestCase("Order", "OrderDate.Value", MatchComparison.NotIn)]
        [TestCase("Product", "ReleaseDate.Value", MatchComparison.In)]
        [TestCase("Product", "ReleaseDate.Value", MatchComparison.NotIn)]
        public async Task 日付のInとNotIn(string module, string variable, MatchComparison comparison)
        {
            var values = new List<DateOnly> { new(2026, 1, 1), new(2026, 12, 31), new(2025, 12, 31) };
            var (live, mock) = await BothAsync(module, M(variable, comparison, values), new[] { "Id", variable.Replace(".Value", "") });
            Assert.That(live, Is.EqualTo(mock));
        }

        // ---------------------------------------------------------------- 真偽 (数字の 1 / 0 / 空)

        [TestCase(MatchComparison.Equal, true)]
        [TestCase(MatchComparison.Equal, false)]
        [TestCase(MatchComparison.NotEqual, true)]
        [TestCase(MatchComparison.NotEqual, false)]
        public async Task 真偽の条件(MatchComparison comparison, bool value)
        {
            var (live, mock) = await BothAsync("Customer", M("IsActive.Value", comparison, value), new[] { "Id", "IsActive" });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 真偽と数字の値の読み出し()
        {
            var (live, mock) = await BothAsync("Customer", null, new[] { "Id", "IsActive", "CreditLimit", "LastUpdated" }, new SortCondition { Variable = "Id.Value" });
            Assert.That(live, Is.EqualTo(mock));
        }

        // ---------------------------------------------------------------- ROWMODID を版にした楽観ロック

        async Task<decimal> RowModIdAsync(string id)
        {
            var raw = await Live.SendAsync(HttpMethod.Get, $"Customers({LiveSchema.Text(id)})?$select=ROWMODID");
            using var json = JsonDocument.Parse(raw.Body);
            var element = json.RootElement.TryGetProperty("value", out var array) ? array[0] : json.RootElement;
            return element.GetProperty("ROWMODID").GetDecimal();
        }

        /// <summary>
        /// 既知の制限: ROWMODID は版 (OptimisticLockingField) にできない。実物は $select で読め、$filter にも書けるが、
        /// $metadata の Property に無いので定義 (メタ情報) に列が無く、コネクターは要求を送らずに断る (キーのある表)。
        /// 実物の事実 (読める・条件つきの PATCH の $filter に書ける・更新の後の値) とコネクターの今の動きを確かめる。
        /// </summary>
        [Test]
        public async Task 既知の制限_ROWMODIDは版にできずコネクターは送らずに断る()
        {
            var id = _set.Customers[1];
            var version = await RowModIdAsync(id);
            LiveEnv.Log($"ROWMODID = {version}");

            //実物: ROWMODID を $filter に書いた条件つきの PATCH (合う版 → 1 件・古い版 → 0 件)
            string Filter(decimal v) => "Customers?$filter=" + Uri.EscapeDataString($"(\"CustomerID\" eq {LiveSchema.Text(id)}) and (\"ROWMODID\" eq {v})");
            var current = await Live.SendAsync(HttpMethod.Patch, Filter(version), "{\"Prefecture\":\"京都府\"}");
            var stale = await Live.SendAsync(HttpMethod.Patch, Filter(version), "{\"Prefecture\":\"奈良県\"}");
            var after = await RowModIdAsync(id);
            LiveEnv.Log($"更新の後の ROWMODID = {after}");

            //コネクター: 定義に ROWMODID が無いので、版にすると要求を送らずに断る
            Live.Recorder.Clear();
            var error = Assert.ThrowsAsync<FileMakerException>(() => Live.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers",
                Key = new() { new() { ColumnName = "CustomerID", Value = id } },
                Values = new() { new() { ColumnName = "Prefecture", Value = "大阪府" } },
                ExpectedVersion = new() { ColumnName = "ROWMODID", Value = after },
            }));
            var sent = Live.Recorder.Entries.Where(e => !e.StartsWith("GET")).ToList();
            LiveEnv.Log($"コネクター: {error!.Kind} {error.Message}");
            var prefecture = Field<TextFieldData>(await RowAsync("Customer", id), "Prefecture")!.Value;
            Assert.Multiple(() =>
            {
                Assert.That(current.Status, Is.EqualTo(200), "実物: 版が合う");
                Assert.That(current.Header("fmodata.affected_rows"), Is.EqualTo("1"), "実物: 版が合う");
                Assert.That(stale.Status, Is.EqualTo(200), "実物: 古い版");
                Assert.That(stale.Header("fmodata.affected_rows"), Is.EqualTo("0"), "実物: 古い版");
                Assert.That(error.Kind, Is.EqualTo(FileMakerErrorKind.NotSupported), "コネクター");
                Assert.That(error.Message, Does.Contain("ROWMODID"), "コネクター");
                Assert.That(sent, Is.Empty, "コネクターは書き込みを送らない");
                Assert.That(prefecture, Is.EqualTo("京都府"));
            });
        }
    }
}
