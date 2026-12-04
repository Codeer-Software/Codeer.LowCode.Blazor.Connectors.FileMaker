using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using NUnit.Framework.Interfaces;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server の 1 つの表 (既定 CLBFileMakerTest。列: 主キー (UUID の自動入力・読み取り専用) / 作成情報タイムスタンプ / 修正情報タイムスタンプ /
    /// 作成者 / 修正者 (読み取り専用) / Name (書ける唯一の列)) だけで出来る確認 (手動で流す)。接続先の環境変数は <see cref="LiveEnv"/>。
    /// 期待は「CLB の SQL のデータソースならこうなる」。実物の振る舞いを記録するだけの項目は Assert せず Log に出す。
    /// 行は各テストが自分で作り (Name に CLBLIVE-&lt;実行の印&gt;- の接頭辞。Name を空や他の行の主キーにする行は Id を覚えておく)、最後に全部消す。
    /// 接頭辞が CLBLIVE- でない既存の行は変えない・消さない (別の作業が同じ表に行を足していても結果が変わらないように、条件は自分の行に絞る)。
    /// </summary>
    [Explicit("実物の FileMaker Server が要る")]
    [Category("Live")]
    [NonParallelizable]
    public class LiveSingleTableTest
    {
        const string CommonPrefix = "CLBLIVE-";
        static string Table => LiveEnv.Table;
        const string KeyColumn = "主キー";
        const string StampColumn = "作成情報タイムスタンプ";
        const string CreatorColumn = "作成者";
        const string NameColumn = "Name";

        string _password = null!;
        string _prefix = null!;
        RecordingHandler _recorder = null!;
        FileMakerConnection _connection = null!;
        FileMakerConnector _connector = null!;
        ModuleDataIO _io = null!;
        readonly HashSet<string> _created = new();

        static void Log(string text) => LiveEnv.Log(text);

        // ---------------------------------------------------------------- 準備と後片付け

        static DesignData CreateDesign()
        {
            var design = new DesignData();
            var modules = (IEditableModuleDesign)design.Modules;
            ModuleDesign Module(string name) => new() { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = Table, CanCreate = true, CanUpdate = true, CanDelete = true };

            var t = Module("T");
            t.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            t.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = NameColumn });
            modules.Add(t);

            //フィールド名を CreatedAt / Creator にすると本体のシステムフィールドになるので Stamp / Author
            var stamp = Module("TStamp");
            stamp.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            stamp.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = NameColumn });
            stamp.Fields.Add(new DateTimeFieldDesign { Name = "Stamp", DbColumn = StampColumn });
            modules.Add(stamp);

            var stampUtc = Module("TStampUtc");
            stampUtc.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            stampUtc.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = NameColumn });
            stampUtc.Fields.Add(new DateTimeFieldDesign { Name = "Stamp", DbColumn = StampColumn, SaveAsUtc = true });
            modules.Add(stampUtc);

            var readOnly = Module("TReadOnly");
            readOnly.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            readOnly.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = NameColumn });
            readOnly.Fields.Add(new TextFieldDesign { Name = "Author", DbColumn = CreatorColumn });
            modules.Add(readOnly);

            //自己結合: 子の Name に親の主キーを入れる
            var child = Module("TChild");
            child.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            child.Fields.Add(new LinkFieldDesign { Name = "Ref", DbColumn = NameColumn, SearchCondition = new SearchCondition("T"), ValueVariable = "Id.Value", DisplayTextVariable = "Name.Value" });
            child.Fields.Add(new TextFieldDesign { Name = "Ref.Name", DbColumn = NameColumn });
            modules.Add(child);

            var parent = Module("TParent");
            parent.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            parent.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = NameColumn });
            parent.Fields.Add(new ListFieldDesign
            {
                Name = "Children",
                SearchCondition = new SearchCondition("TChild")
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Ref.Value", Comparison = MatchComparison.Equal, Variable = "Id.Value" }),
                },
            });
            modules.Add(parent);

            //無い列
            var missingColumn = Module("TMissingColumn");
            missingColumn.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = KeyColumn });
            missingColumn.Fields.Add(new TextFieldDesign { Name = "Missing", DbColumn = "CLBLIVE_NoSuchColumn" });
            modules.Add(missingColumn);

            //無い表
            var missingTable = new ModuleDesign { Name = "TMissingTable", DataSourceName = TestConnections.DataSourceName, DbTable = "CLBLIVE_NoSuchTable" };
            missingTable.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            modules.Add(missingTable);

            LiveEnv.AdjustDesign(design);
            return design;
        }

        (FileMakerConnection Connection, ModuleDataIO IO) Create(Action<FileMakerConnectionSettings>? edit = null, HttpMessageHandler? handler = null)
        {
            var connection = new FileMakerConnection(LiveEnv.CreateSettings(_password, edit), handler ?? new RecordingHandler(LiveEnv.CreateHandler()));
            var connector = new FileMakerConnector(connection);
            var io = new ModuleDataIO(CreateDesign(), new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { connector } }, null!);
            return (connection, io);
        }

        [OneTimeSetUp]
        public async Task OneTimeSetUp()
        {
            _password = LiveEnv.RequirePassword();
            _prefix = CommonPrefix + DateTime.Now.ToString("MMddHHmmss") + "-";
            _recorder = new RecordingHandler(LiveEnv.CreateHandler());
            _connection = new FileMakerConnection(LiveEnv.CreateSettings(_password), _recorder);
            _connector = new FileMakerConnector(_connection);
            _io = new ModuleDataIO(CreateDesign(), new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { _connector } }, null!);
            Log($"実行の印 = {_prefix}");
            //前の実行で残った行 (CLBLIVE- の接頭辞) を消す
            await CleanUpAsync();
        }

        [OneTimeTearDown]
        public async Task OneTimeTearDown()
        {
            if (_io != null) await CleanUpAsync();
            _recorder?.Dispose();
        }

        [SetUp]
        public void SetUp() => _recorder?.Clear();

        [TearDown]
        public void TearDown()
        {
            //失敗したテストは送った要求と応答を出す (切り分け用)
            if (TestContext.CurrentContext.Result.Outcome.Status != TestStatus.Passed && _recorder != null)
            {
                Log("---- 要求と応答 (最後の 40 件) ----");
                foreach (var e in _recorder.Entries.TakeLast(40)) Log(e);
            }
        }

        async Task CleanUpAsync()
        {
            var ids = new HashSet<string>(_created);
            var rows = await _io.GetListAsync(new SearchCondition("T") { Condition = Match("Name.Value", MatchComparison.Like, Text(CommonPrefix)) }, 0);
            foreach (var row in rows.Items)
            {
                if (NameOf(row)?.Contains(CommonPrefix, StringComparison.Ordinal) == true) ids.Add(Id(row));
            }
            var failed = 0;
            foreach (var id in ids)
            {
                var result = (await _io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "T", Id = id, Delete = new() { new ModuleDeleteInfo { ModuleName = "T", Id = id } } } })).Single();
                if (!string.IsNullOrEmpty(result.ExceptionMessage))
                {
                    failed++;
                    Log($"後片付けの削除に失敗 {id}: {result.ExceptionMessage}");
                }
            }
            Log($"後片付け: {ids.Count} 行を削除 (失敗 {failed})");
            _created.Clear();
        }

        // ---------------------------------------------------------------- 道具

        static StringValue Text(string value) => new() { Value = value };

        static string? NameOf(ModuleData row) => Field<TextFieldData>(row, "Name")?.Value;

        static MatchConditionBase Not(MatchConditionBase condition)
        {
            var not = MultiMatchCondition.And(condition);
            ((MultiMatchCondition)not).IsNot = true;
            return not;
        }

        static MatchConditionBase IdIn(IEnumerable<string> ids) => Match("Id.Value", MatchComparison.In, MultiTypeValue.Create(ids.ToList()));

        static void AssertSucceeded(ModuleSubmitResult result) => Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);

        async Task<string> AddAsync(string? name, string module = "T", Action<ModuleData>? fill = null)
        {
            var result = await TryAddAsync(name, module, fill);
            AssertSucceeded(result);
            Assert.That(result.DestinationId, Is.Not.Empty);
            return result.DestinationId;
        }

        async Task<ModuleSubmitResult> TryAddAsync(string? name, string module = "T", Action<ModuleData>? fill = null)
        {
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = tempId;
            data.Fields["Name"] = new TextFieldData { Value = name };
            fill?.Invoke(data);
            var result = (await _io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = tempId.Value!, Add = new() { data } } })).Single();
            if (!string.IsNullOrEmpty(result.DestinationId) && result.DestinationId != tempId.Value) _created.Add(result.DestinationId);
            return result;
        }

        async Task<List<string>> AddManyAsync(IEnumerable<string?> names)
        {
            var submits = new List<ModuleSubmitData>();
            foreach (var name in names)
            {
                var tempId = IdFieldData.NewId();
                var data = new ModuleData { Name = "T" };
                data.Fields["Id"] = tempId;
                data.Fields["Name"] = new TextFieldData { Value = name };
                submits.Add(new ModuleSubmitData { ModuleName = "T", Id = tempId.Value!, Add = new() { data } });
            }
            var results = await _io.SubmitWithTransactionAsync(submits);
            foreach (var result in results)
            {
                if (!string.IsNullOrEmpty(result.DestinationId)) _created.Add(result.DestinationId);
            }
            Assert.That(results.Select(e => e.ExceptionMessage), Is.All.Empty, string.Join(" / ", results.Select(e => e.ExceptionMessage)));
            return results.Select(e => e.DestinationId).ToList();
        }

        async Task<ModuleSubmitResult> UpdateAsync(string id, string? name, string module = "T", Action<ModuleData>? fill = null)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Name"] = new TextFieldData { Value = name };
            fill?.Invoke(data);
            return (await _io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } } })).Single();
        }

        async Task<ModuleSubmitResult> DeleteAsync(string id)
            => (await _io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "T", Id = id, Delete = new() { new ModuleDeleteInfo { ModuleName = "T", Id = id } } } })).Single();

        async Task<List<ModuleData>> ListAsync(string module, MatchConditionBase? condition, params SortCondition[] sorts)
        {
            var search = new SearchCondition(module) { Condition = condition };
            search.SortConditions.AddRange(sorts);
            return (await _io.GetListAsync(search, 0)).Items;
        }

        async Task<List<string>> IdsAsync(string module, MatchConditionBase? condition, params SortCondition[] sorts)
            => (await ListAsync(module, condition, sorts)).Select(Id).ToList();

        async Task<ModuleData?> DetailAsync(string id, string module = "T")
            => (await ListAsync(module, Match("Id.Value", MatchComparison.Equal, Text(id)))).SingleOrDefault();

        static string Show(string? value) => value == null ? "(null)" : JsonSerializer.Serialize(value);

        // ---------------------------------------------------------------- 1. 削除・無い Id の更新と削除

        [Test]
        public async Task 削除した行は再取得で無い()
        {
            var id = await AddAsync(_prefix + "DEL-1");
            Assert.That(await DetailAsync(id), Is.Not.Null);

            AssertSucceeded(await DeleteAsync(id));

            Assert.That(await DetailAsync(id), Is.Null);
            Assert.That(await IdsAsync("T", Match("Name.Value", MatchComparison.Equal, Text(_prefix + "DEL-1"))), Is.Empty);
        }

        [Test]
        public async Task 無いIdの削除は0件として通り無いIdの更新は失敗して行を作らない()
        {
            var missing = _prefix + "NOKEY";
            _created.Add(missing);

            var updated = await UpdateAsync(missing, _prefix + "GHOST");
            var deleted = await DeleteAsync(missing);
            Log($"無い Id の更新: 例外='{updated.ExceptionMessage}' / 削除: 例外='{deleted.ExceptionMessage}'");

            //SQL と同じ: 0 行の update は失敗 (本体が更新の件数を見る)・0 行の delete は通る
            Assert.That(updated.ExceptionMessage, Is.Not.Empty);
            Assert.That(deleted.ExceptionMessage, Is.Empty);
            //行が作られていない (キーでも値でも)
            Assert.That(await DetailAsync(missing), Is.Null);
            Assert.That(await IdsAsync("T", Match("Name.Value", MatchComparison.Equal, Text(_prefix + "GHOST"))), Is.Empty);
            Assert.That(await _connection.ReadCountAsync(_connection.TableUrl(Table) + "/$count?$filter=" + Uri.EscapeDataString($"\"{KeyColumn}\" eq '{missing}'")), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- 2. 空の値

        [Test]
        public async Task 空の値の作成と更新とnullと3値論理の条件()
        {
            var createdNull = await AddAsync(null);
            var updatedNull = await AddAsync(_prefix + "NULL-B");
            AssertSucceeded(await UpdateAsync(updatedNull, null));
            var empty = await AddAsync(_prefix + "NULL-C");
            AssertSucceeded(await UpdateAsync(empty, ""));
            var x = await AddAsync(_prefix + "NULL-x");
            var y = await AddAsync(_prefix + "NULL-y");
            var createdEmpty = await AddAsync("");
            var mine = new[] { createdNull, updatedNull, empty, x, y, createdEmpty };

            var values = new Dictionary<string, string?>();
            foreach (var id in mine) values[id] = NameOf((await DetailAsync(id))!);
            Log($"読み直した値: null で作成={Show(values[createdNull])} null に更新={Show(values[updatedNull])} \"\" に更新={Show(values[empty])} \"\" で作成={Show(values[createdEmpty])}");

            Assert.That(values[createdNull], Is.Null);
            Assert.That(values[updatedNull], Is.Null);
            //FileMaker は空と "" を区別しない (コネクターは "" を null で読む)
            Assert.That(values[empty], Is.Null.Or.Empty);
            Assert.That(values[createdEmpty], Is.Null.Or.Empty);

            async Task<HashSet<string>> Where(MatchConditionBase condition) => (await IdsAsync("T", MultiMatchCondition.And(IdIn(mine), condition))).ToHashSet();
            HashSet<string> Expected(Func<string?, bool> predicate) => mine.Where(e => predicate(values[e])).ToHashSet();

            var isNull = await Where(Match("Name.Value", MatchComparison.Equal, new NullValue()));
            var notNull = await Where(Match("Name.Value", MatchComparison.NotEqual, new NullValue()));
            var notX = await Where(Match("Name.Value", MatchComparison.NotEqual, Text(_prefix + "NULL-x")));
            var notLikeY = await Where(Not(Match("Name.Value", MatchComparison.Like, Text("NULL-y"))));
            var notInX = await Where(Match("Name.Value", MatchComparison.NotIn, MultiTypeValue.Create(new List<string> { _prefix + "NULL-x" })));
            var notEqualX = await Where(Not(Match("Name.Value", MatchComparison.Equal, Text(_prefix + "NULL-x"))));

            Assert.Multiple(() =>
            {
                Assert.That(isNull, Is.EquivalentTo(Expected(e => string.IsNullOrEmpty(e))), "Equal null");
                Assert.That(notNull, Is.EquivalentTo(Expected(e => !string.IsNullOrEmpty(e))), "NotEqual null");
                //SQL の 3 値論理: 空の行は <> 'x' にも not like にも not in にも入らない
                Assert.That(notX, Is.EquivalentTo(new[] { y }), "NotEqual 'x'");
                Assert.That(notLikeY, Is.EquivalentTo(new[] { x }), "not Like 'y'");
                Assert.That(notInX, Is.EquivalentTo(new[] { y }), "NotIn ['x']");
                Assert.That(notEqualX, Is.EquivalentTo(new[] { y }), "not (= 'x')");
            });
        }

        // ---------------------------------------------------------------- 3. 文字

        static readonly (string Label, string Text)[] SpecialTexts =
        {
            ("アポストロフィ", "O'Hara 'q'"),
            ("二重引用符", "say \"hi\""),
            ("カンマ", "a,b,,c"),
            ("アンド", "A&B=C"),
            ("シャープ", "#1 #tag"),
            ("パーセント", "50% off %20"),
            ("プラス", "1+1 a+b"),
            ("スラッシュ", "a/b//c"),
            ("バックスラッシュ", "C:\\dir\\x"),
            ("疑問符", "why? ?x=1"),
            ("かっこ", "f(x) (y)"),
            ("日本語", "日本語の値・ｶﾀｶﾅ・ー〜"),
            ("絵文字", "絵文字😀👍🏽👨‍👩‍👧"),
            ("改行LF", "1行目\n2行目"),
            ("改行CRLF", "1行目\r\n2行目"),
            ("タブ", "a\tb"),
            ("末尾の空白", "trail  "),
            ("全角空白", "全角　空白"),
        };

        [Test]
        public async Task 記号と日本語と絵文字と改行と長い文字を書いて読んで探す()
        {
            var rows = SpecialTexts.Select((e, i) => (e.Label, Part: e.Text, Name: $"{_prefix}S{i:00}-{e.Text}")).ToList();
            rows.Add(("先頭の空白", "lead", "  " + _prefix + "S90-lead"));
            var longName = _prefix + "S91-";
            longName += string.Concat(Enumerable.Repeat("あいうえおABCDE", 200))[..(2000 - longName.Length)];
            rows.Add(("長い文字 2000 字", "S91-", longName));

            var failures = new List<string>();
            var createdHere = new List<string>();
            foreach (var row in rows)
            {
                string id;
                try
                {
                    var result = await TryAddAsync(row.Name);
                    if (!string.IsNullOrEmpty(result.ExceptionMessage))
                    {
                        failures.Add($"{row.Label}: 作成に失敗 {result.ExceptionMessage}");
                        continue;
                    }
                    id = result.DestinationId;
                    createdHere.Add(id);
                }
                catch (Exception e)
                {
                    failures.Add($"{row.Label}: 作成で例外 {e.GetType().Name}: {e.Message}");
                    continue;
                }

                try
                {
                    var read = NameOf((await DetailAsync(id))!);
                    if (read != row.Name) failures.Add($"{row.Label}: 再取得の値が違う 書いた={Show(LiveEnv.Short(row.Name, 80))} 読んだ={Show(read == null ? null : LiveEnv.Short(read, 80))} (長さ {row.Name.Length} → {read?.Length})");
                }
                catch (Exception e)
                {
                    failures.Add($"{row.Label}: 再取得で例外 {e.GetType().Name}: {e.Message}");
                }

                //長い文字 2000 字の完全一致は URL が 8,176 バイトを超える (日本語は URL で 1 字 9 バイト)。実物は 414 で、URL が長すぎるエラーになる
                var tooLong = row.Name == longName;
                try
                {
                    var equal = await IdsAsync("T", Match("Name.Value", MatchComparison.Equal, Text(row.Name)));
                    if (tooLong) failures.Add($"{row.Label}: 完全一致の検索が URL が長すぎるエラーにならない [{string.Join(",", equal)}]");
                    else if (!equal.SequenceEqual(new[] { id })) failures.Add($"{row.Label}: 完全一致の検索 = [{string.Join(",", equal)}] (期待 [{id}])");
                }
                catch (FileMakerException e) when (tooLong)
                {
                    if (e.Kind != FileMakerErrorKind.InvalidRequest || !e.Message.Contains("URL is too long"))
                        failures.Add($"{row.Label}: 完全一致の検索のエラーが URL が長すぎる旨でない {e.Kind}: {LiveEnv.Short(e.Message, 300)}");
                }
                catch (Exception e)
                {
                    failures.Add($"{row.Label}: 完全一致の検索で例外 {e.GetType().Name}: {LiveEnv.Short(e.Message, 300)}");
                }

                try
                {
                    var like = await IdsAsync("T", MultiMatchCondition.And(Match("Name.Value", MatchComparison.Like, Text(_prefix)), Match("Name.Value", MatchComparison.Like, Text(row.Part))));
                    if (!like.Contains(id)) failures.Add($"{row.Label}: 部分一致 {Show(row.Part)} で見つからない [{string.Join(",", like)}]");
                }
                catch (Exception e)
                {
                    failures.Add($"{row.Label}: 部分一致の検索で例外 {e.GetType().Name}: {LiveEnv.Short(e.Message, 300)}");
                }
            }

            //この表の行を読むほかのテスト (一覧をまたぐ条件は表の全部の行から値を集める) に長い文字の行が効かないように、ここで消す
            foreach (var id in createdHere) AssertSucceeded(await DeleteAsync(id));

            foreach (var f in failures) Log("失敗: " + f);
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        [Test]
        public async Task 部分一致のパーセントとアンダースコアは文字として効く()
        {
            var hit = await AddAsync(_prefix + "W1-100%_off");
            var miss = await AddAsync(_prefix + "W2-1000off");
            var mine = new[] { hit, miss };

            async Task<List<string>> Like(string text) => await IdsAsync("T", MultiMatchCondition.And(IdIn(mine), Match("Name.Value", MatchComparison.Like, Text(text))));

            var percentUnderscore = await Like("%_");
            var zeroPercent = await Like("0%");
            var underscore = await Like("_");
            var oneUnderscoreZero = await Like("10_0");
            Assert.Multiple(() =>
            {
                Assert.That(percentUnderscore, Is.EqualTo(new[] { hit }), "%_");
                Assert.That(zeroPercent, Is.EqualTo(new[] { hit }), "0%");
                Assert.That(underscore, Is.EqualTo(new[] { hit }), "_");
                Assert.That(oneUnderscoreZero, Is.Empty, "10_0");
            });
        }

        // ---------------------------------------------------------------- 4. 大文字小文字・全角半角・ひらがなカタカナ (記録だけ)

        [Test]
        public async Task 大文字小文字と全角半角とかなの比較と並びを記録する()
        {
            var labels = new[] { "abc", "ABC", "Abc", "ａｂｃ", "ＡＢＣ", "あいう", "アイウ", "ｱｲｳ", "ガ", "ｶﾞ", "か" };
            var ids = await AddManyAsync(labels.Select(e => _prefix + "K-" + e));
            var byId = ids.Zip(labels).ToDictionary(e => e.First, e => e.Second);

            async Task Record(string title, MatchConditionBase condition)
            {
                try
                {
                    var found = await IdsAsync("T", MultiMatchCondition.And(IdIn(ids), condition));
                    Log($"{title}: [{string.Join(", ", found.Select(e => byId[e]))}]");
                }
                catch (Exception e)
                {
                    Log($"{title}: 例外 {e.GetType().Name}: {LiveEnv.Short(e.Message, 300)}");
                }
            }

            foreach (var value in new[] { "abc", "ＡＢＣ", "あいう", "ｱｲｳ", "ガ" })
            {
                await Record($"Equal '{value}'", Match("Name.Value", MatchComparison.Equal, Text(_prefix + "K-" + value)));
                await Record($"Like '{value}'", Match("Name.Value", MatchComparison.Like, Text("K-" + value)));
                //先頭一致の比較は無いので、範囲 (>= 値 and < 値 + U+FFFF) で同じ意味にする
                await Record($"先頭一致 (範囲) '{value}'", MultiMatchCondition.And(
                    Match("Name.Value", MatchComparison.GreaterThanOrEqual, Text(_prefix + "K-" + value)),
                    Match("Name.Value", MatchComparison.LessThan, Text(_prefix + "K-" + value + "\uffff"))));
                await Record($"In ['{value}']", Match("Name.Value", MatchComparison.In, MultiTypeValue.Create(new List<string> { _prefix + "K-" + value })));
            }

            var ascending = await IdsAsync("T", IdIn(ids), new SortCondition { Variable = "Name.Value" });
            var descending = await IdsAsync("T", IdIn(ids), new SortCondition { Variable = "Name.Value", IsDescending = true });
            Log($"Name の昇順: [{string.Join(", ", ascending.Select(e => byId[e]))}]");
            Log($"Name の降順: [{string.Join(", ", descending.Select(e => byId[e]))}]");
            Log($"序数の昇順 (参考): [{string.Join(", ", labels.OrderBy(e => e, StringComparer.Ordinal))}]");
            Assert.That(ascending, Is.EquivalentTo(ids));
        }

        // ---------------------------------------------------------------- 5. 並び・ページ

        [Test]
        public async Task 並びとページは重複も抜けもなく件数が合う()
        {
            var numbers = Enumerable.Range(0, 25).OrderBy(e => (e * 7) % 25).ToList();
            var ids = await AddManyAsync(numbers.Select(e => $"{_prefix}PG{e:00}"));
            var names = numbers.Select(e => $"{_prefix}PG{e:00}").ToList();
            var byName = names.Zip(ids).ToDictionary(e => e.First, e => e.Second);

            foreach (var descending in new[] { false, true })
            {
                var condition = new SearchCondition("T") { LimitCount = 10, Condition = Match("Name.Value", MatchComparison.Like, Text(_prefix + "PG")) };
                condition.SortConditions.Add(new SortCondition { Variable = "Name.Value", IsDescending = descending });
                var pages = new List<List<string>>();
                var totals = new List<int>();
                for (var page = 0; page < 3; page++)
                {
                    var result = await _io.GetListAsync(condition, page);
                    totals.Add(result.TotalCount);
                    pages.Add(result.Items.Select(Id).ToList());
                }
                var ordered = descending ? names.OrderByDescending(e => e, StringComparer.Ordinal) : names.OrderBy(e => e, StringComparer.Ordinal);
                var label = descending ? "降順" : "昇順";
                Assert.That(totals, Is.All.EqualTo(25), label);
                Assert.That(pages.Select(e => e.Count), Is.EqualTo(new[] { 10, 10, 5 }), label);
                Assert.That(pages.SelectMany(e => e), Is.EqualTo(ordered.Select(e => byName[e])), label);
            }
        }

        [Test]
        public async Task 空の値の並びの位置を記録する()
        {
            var ids = await AddManyAsync(new[] { _prefix + "N-b", null, _prefix + "N-a", null, _prefix + "N-c" });
            var label = ids.Zip(new[] { "b", "(null1)", "a", "(null2)", "c" }).ToDictionary(e => e.First, e => e.Second);

            foreach (var descending in new[] { false, true })
            {
                var all = await IdsAsync("T", IdIn(ids), new SortCondition { Variable = "Name.Value", IsDescending = descending });
                var condition = new SearchCondition("T") { LimitCount = 3, Condition = IdIn(ids) };
                condition.SortConditions.Add(new SortCondition { Variable = "Name.Value", IsDescending = descending });
                var paged = new List<string>();
                for (var page = 0; page < 2; page++) paged.AddRange((await _io.GetListAsync(condition, page)).Items.Select(Id));
                Log($"{(descending ? "降順" : "昇順")} (ページなし): [{string.Join(", ", all.Select(e => label[e]))}] / (3 件ずつ): [{string.Join(", ", paged.Select(e => label[e]))}]");
                Assert.That(all, Is.EquivalentTo(ids));
                Assert.That(paged, Is.EquivalentTo(ids));
            }
        }

        // ---------------------------------------------------------------- 6. In の多数の値

        [TestCase(3)]
        [TestCase(300)]
        [TestCase(3000)]
        public async Task Inに多数の値を並べても自分の行だけが返る(int count)
        {
            var names = new[] { _prefix + $"IN{count}-1", _prefix + $"IN{count}-2", _prefix + $"IN{count}-3" };
            var ids = await AddManyAsync(names);
            var values = names.Concat(Enumerable.Range(0, count - 3).Select(i => $"{_prefix}IN{count}-dummy-{i:0000}")).ToList();
            var idValues = ids.Concat(Enumerable.Range(0, count - 3).Select(i => Guid.NewGuid().ToString().ToUpperInvariant())).ToList();

            _recorder.Clear();
            Exception? nameError = null, idError = null;
            List<string>? byName = null, byId = null;
            try
            {
                byName = await IdsAsync("T", Match("Name.Value", MatchComparison.In, MultiTypeValue.Create(values)));
            }
            catch (Exception e)
            {
                nameError = e;
            }
            var nameRequests = _recorder.Entries;
            _recorder.Clear();
            try
            {
                byId = await IdsAsync("T", IdIn(idValues));
            }
            catch (Exception e)
            {
                idError = e;
            }
            var idRequests = _recorder.Entries;

            static int UrlLength(string entry)
            {
                var start = entry.IndexOf("(URL ", StringComparison.Ordinal) + 5;
                return int.Parse(entry[start..entry.IndexOf(' ', start)]);
            }
            Log($"Name In {count} 個: 要求 {nameRequests.Count} 回・URL の最大 {nameRequests.Select(UrlLength).DefaultIfEmpty().Max()} 文字・結果 {(nameError == null ? byName!.Count + " 行" : "例外 " + nameError.GetType().Name + ": " + LiveEnv.Short(nameError.Message, 300))}");
            foreach (var e in nameRequests.Where(e => !e.Contains(" → 200"))) Log("  " + LiveEnv.Short(e, 600));
            Log($"Id In {count} 個: 要求 {idRequests.Count} 回・URL の最大 {idRequests.Select(UrlLength).DefaultIfEmpty().Max()} 文字・結果 {(idError == null ? byId!.Count + " 行" : "例外 " + idError.GetType().Name + ": " + LiveEnv.Short(idError.Message, 300))}");
            foreach (var e in idRequests.Where(e => !e.Contains(" → 200"))) Log("  " + LiveEnv.Short(e, 600));

            Assert.Multiple(() =>
            {
                Assert.That(nameError, Is.Null, "Name In");
                Assert.That(byName, Is.EquivalentTo(ids), "Name In");
                Assert.That(idError, Is.Null, "Id In");
                Assert.That(byId, Is.EquivalentTo(ids), "Id In");
            });
        }

        //要求の記録 → URL の長さ (AbsoluteUri の文字数。パス + 問い合わせより長い)
        static int RecordedUrlLength(string entry)
        {
            var start = entry.IndexOf("(URL ", StringComparison.Ordinal) + 5;
            return int.Parse(entry[start..entry.IndexOf(' ', start)]);
        }

        //短い架空の値 (ほかの行の Name と重ならない形。URL で 1 つ 42 バイトほど = "(\"Name\" eq '_z001') or " を符号化した長さ)
        static IEnumerable<string> ShortDummies(int count) => Enumerable.Range(0, count).Select(i => "_z" + i.ToString("000"));

        [Test]
        public async Task 短い値150個のInは1回の要求でページングと件数が正しい()
        {
            var names = Enumerable.Range(0, 5).Select(i => $"{_prefix}S{i}").ToList();
            var ids = await AddManyAsync(names);
            //値は 150 個 (自分の行 5 つと、短い架空の値 145 個)。URL にして 6,300 バイトほどで、1 回の要求に入る
            var values = names.Concat(ShortDummies(145)).ToList();
            var condition = Match("Name.Value", MatchComparison.In, MultiTypeValue.Create(values));
            var all = await IdsAsync("T", condition);
            Assert.That(all, Is.EquivalentTo(ids));

            var pages = new List<string>();
            var totals = new List<int>();
            var requests = new List<List<string>>();
            for (var page = 0; page < 3; page++)
            {
                _recorder.Clear();
                var result = await _io.GetListAsync(new SearchCondition("T") { Condition = condition, LimitCount = 2 }, page);
                requests.Add(_recorder.Entries);
                totals.Add(result.TotalCount);
                pages.AddRange(result.Items.Select(Id));
            }
            foreach (var (entries, page) in requests.Select((e, i) => (e, i)))
                Log($"ページ {page}: 要求 {entries.Count} 回・URL の最大 {entries.Select(RecordedUrlLength).DefaultIfEmpty().Max()} 文字");

            //並び (本体の既定の並び) は同じ条件のページなしの読み出しと同じ・重複も抜けもない
            Assert.That(pages, Is.EqualTo(all));
            Assert.That(totals, Is.All.EqualTo(5));
            foreach (var entries in requests)
            {
                //一覧は $top / $skip 付きの 1 回 (全部読む経路に落ちない)・件数は $count の 1 回
                var lists = entries.Where(e => e.StartsWith("GET ", StringComparison.Ordinal) && !e.Contains("/$count", StringComparison.Ordinal)).ToList();
                Assert.That(lists, Has.Count.EqualTo(1), string.Join("\n", entries.Select(e => LiveEnv.Short(e, 300))));
                Assert.That(lists[0], Does.Contain("$top=2"));
                Assert.That(entries.Count(e => e.Contains("/$count", StringComparison.Ordinal)), Is.EqualTo(1));
                Assert.That(entries.Select(RecordedUrlLength), Has.All.LessThanOrEqualTo(8176));
                Assert.That(entries, Has.All.Contain(" → 200"));
            }
        }

        [Test]
        public async Task 短い値150個のNotInは1回の要求で通る()
        {
            var names = Enumerable.Range(0, 5).Select(i => $"{_prefix}NI{i}").ToList();
            var ids = await AddManyAsync(names);
            //自分の行のうち 2 つと、短い架空の値 148 個を除く
            var values = names.Take(2).Concat(ShortDummies(148)).ToList();
            var condition = MultiMatchCondition.And(
                Match("Name.Value", MatchComparison.Like, Text(_prefix + "NI")),
                Match("Name.Value", MatchComparison.NotIn, MultiTypeValue.Create(values)));

            _recorder.Clear();
            var result = await _io.GetListAsync(new SearchCondition("T") { Condition = condition, LimitCount = 10 }, 0);
            var entries = _recorder.Entries;
            Log($"NotIn 150 個: 要求 {entries.Count} 回・URL の最大 {entries.Select(RecordedUrlLength).DefaultIfEmpty().Max()} 文字");

            Assert.That(result.Items.Select(Id), Is.EquivalentTo(ids.Skip(2)));
            Assert.That(result.TotalCount, Is.EqualTo(3));
            var lists = entries.Where(e => e.StartsWith("GET ", StringComparison.Ordinal) && !e.Contains("/$count", StringComparison.Ordinal)).ToList();
            Assert.That(lists, Has.Count.EqualTo(1), string.Join("\n", entries.Select(e => LiveEnv.Short(e, 300))));
            Assert.That(lists[0], Does.Contain("$top=10"));
            Assert.That(entries.Count(e => e.Contains("/$count", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(entries.Select(RecordedUrlLength), Has.All.LessThanOrEqualTo(8176));
            Assert.That(entries, Has.All.Contain(" → 200"));
        }

        // ---------------------------------------------------------------- 7. 日時

        static DateTime Second(DateTime value) => new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, value.Kind);

        [Test]
        public async Task タイムスタンプは壁時計の今の時刻で読めて条件と並びに使える()
        {
            var before = Second(DateTime.Now).AddSeconds(-10);
            var first = await AddAsync(_prefix + "TS-1", "TStamp");
            await Task.Delay(1100);
            var second = await AddAsync(_prefix + "TS-2", "TStamp");
            var after = Second(DateTime.Now).AddSeconds(10);
            var mine = new[] { first, second };

            var stamp = Field<DateTimeFieldData>((await DetailAsync(first, "TStamp"))!, "Stamp")!.Value;
            var stampUtc = Field<DateTimeFieldData>((await DetailAsync(first, "TStampUtc"))!, "Stamp")!.Value;
            Log($"作成情報タイムスタンプ: SaveAsUtc=false → {stamp:O} / SaveAsUtc=true → {stampUtc:O} / 作る前の時刻 (このPC) {before:O} / 後 {after:O} / UTC の今 {DateTime.UtcNow:O}");
            Assert.That(stamp, Is.Not.Null);
            //FileMaker のタイムスタンプは壁時計 (サーバーの地域の時刻)。このPCとサーバーが同じ時差ならずれない
            Assert.That(stamp!.Value, Is.InRange(before, after), "SaveAsUtc=false");
            //本体は SaveAsUtc でも読んだ値をそのまま返す (UTC として扱うのは画面)
            Assert.That(stampUtc, Is.EqualTo(stamp), "SaveAsUtc=true");
            if (Math.Abs((stamp.Value - DateTime.UtcNow).TotalMinutes) > 5) Log("記録: SaveAsUtc=true のフィールドで読むと、画面は UTC と見なして時差の分ずれる (FileMaker の自動入力は壁時計)");

            var stamps = new Dictionary<string, DateTime>();
            foreach (var id in mine) stamps[id] = Field<DateTimeFieldData>((await DetailAsync(id, "TStamp"))!, "Stamp")!.Value!.Value;

            async Task<List<string>> Where(MatchConditionBase? condition, params SortCondition[] sorts)
                => await IdsAsync("TStamp", condition == null ? IdIn(mine) : MultiMatchCondition.And(IdIn(mine), condition), sorts);

            var geBefore = await Where(Match("Stamp.Value", MatchComparison.GreaterThanOrEqual, new DateTimeValue { Value = before }));
            var ltAfter = await Where(Match("Stamp.Value", MatchComparison.LessThan, new DateTimeValue { Value = after }));
            var ltBefore = await Where(Match("Stamp.Value", MatchComparison.LessThan, new DateTimeValue { Value = before }));
            var geAfter = await Where(Match("Stamp.Value", MatchComparison.GreaterThanOrEqual, new DateTimeValue { Value = after }));
            var gtFirst = await Where(Match("Stamp.Value", MatchComparison.GreaterThan, new DateTimeValue { Value = stamps[first] }));
            var eqFirst = await Where(Match("Stamp.Value", MatchComparison.Equal, new DateTimeValue { Value = stamps[first] }));
            var desc = await Where(null, new SortCondition { Variable = "Stamp.Value", IsDescending = true });
            var asc = await Where(null, new SortCondition { Variable = "Stamp.Value" });
            Assert.Multiple(() =>
            {
                Assert.That(geBefore, Is.EquivalentTo(mine), ">= 前");
                Assert.That(ltAfter, Is.EquivalentTo(mine), "< 後");
                Assert.That(ltBefore, Is.Empty, "< 前");
                Assert.That(geAfter, Is.Empty, ">= 後");
                //2 行目だけ (1 行目の時刻より後)
                Assert.That(gtFirst, Is.EqualTo(stamps[second] > stamps[first] ? new[] { second } : Array.Empty<string>()), "> 1 行目");
                Assert.That(eqFirst, Is.EqualTo(new[] { first }), "= 1 行目");
                Assert.That(desc, Is.EqualTo(new[] { second, first }), "降順");
                Assert.That(asc, Is.EqualTo(new[] { first, second }), "昇順");
            });
        }

        static ConnectorColumnRef C(string name) => new() { Name = name };

        [Test]
        public async Task タイムスタンプの列を日付の値と比べるとDBと同じ意味()
        {
            var id = await AddAsync(_prefix + "TD-1", "TStamp");
            var stamp = Field<DateTimeFieldData>((await DetailAsync(id, "TStamp"))!, "Stamp")!.Value!.Value;
            var today = DateOnly.FromDateTime(stamp);
            Log($"行のタイムスタンプ {stamp:O} / 日付 {today:yyyy-MM-dd}");

            //部品を直接渡す (MockDateComparisonTest と同じ形)。日付は 0:00 の日時として比べる
            async Task<List<string>> Where(ConnectorComparison comparison, DateOnly value)
            {
                var query = new ConnectorSelectQuery
                {
                    Source = new ConnectorRowSource
                    {
                        TableName = Table,
                        Where = new ConnectorAndCondition
                        {
                            Conditions =
                            {
                                new ConnectorCompareCondition { Column = C(KeyColumn), Comparison = ConnectorComparison.Equal, Value = id },
                                new ConnectorCompareCondition { Column = C(StampColumn), Comparison = comparison, Value = value },
                            },
                        },
                    },
                    Columns = { C(KeyColumn) },
                };
                return (await _connector.SelectAsync(query)).Rows.Select(e => (string)e[0]!).ToList();
            }

            var one = new[] { id };
            var none = Array.Empty<string>();
            var results = new Dictionary<string, (List<string> Actual, string[] Expected)>();
            async Task Check(string label, ConnectorComparison comparison, DateOnly value, string[] expected)
            {
                try
                {
                    results[label] = (await Where(comparison, value), expected);
                }
                catch (Exception e)
                {
                    results[label] = (new List<string> { "例外 " + e.GetType().Name + ": " + LiveEnv.Short(e.Message, 300) }, expected);
                }
            }
            await Check(">= 今日", ConnectorComparison.GreaterThanOrEqual, today, one);
            await Check("> 今日 (0:00 より後)", ConnectorComparison.GreaterThan, today, stamp.TimeOfDay > TimeSpan.Zero ? one : none);
            await Check("< 明日", ConnectorComparison.LessThan, today.AddDays(1), one);
            await Check("<= 今日", ConnectorComparison.LessThanOrEqual, today, stamp.TimeOfDay == TimeSpan.Zero ? one : none);
            await Check("< 今日", ConnectorComparison.LessThan, today, none);
            await Check("= 今日 (時刻があれば 0 行)", ConnectorComparison.Equal, today, stamp.TimeOfDay == TimeSpan.Zero ? one : none);
            await Check("<> 今日", ConnectorComparison.NotEqual, today, stamp.TimeOfDay == TimeSpan.Zero ? none : one);
            Assert.Multiple(() =>
            {
                foreach (var (label, (actual, expected)) in results) Assert.That(actual, Is.EqualTo(expected), label);
            });
        }

        // ---------------------------------------------------------------- 8. 集計

        [Test]
        public async Task 件数とNameごとの件数とタイムスタンプの最小最大と集計後の条件と並びと上限と日付の期間()
        {
            var names = new[] { "AGG-a", "AGG-a", "AGG-b", "AGG-a", "AGG-b" }.Select(e => _prefix + e).ToList();
            var ids = await AddManyAsync(names);
            var stamps = new List<DateTime>();
            foreach (var id in ids) stamps.Add(Field<DateTimeFieldData>((await DetailAsync(id, "TStamp"))!, "Stamp")!.Value!.Value);
            var where = Match("Name.Value", MatchComparison.Like, Text(_prefix + "AGG-"));

            //件数・最小・最大 (軸なし)
            var total = new AggregateCondition("TStamp") { Condition = where };
            total.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            total.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Min, Variable = "Stamp.Value" });
            total.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Max, Variable = "Stamp.Value" });
            total.Measures.Add(new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Name.Value" });
            var totalResult = await _io.AggregateAsync(total);
            var row = totalResult.Rows.Single();
            Log($"軸なし: 件数 {row.Value(0)} 最小 {row.Value(1)} 最大 {row.Value(2)} 重複なし {row.Value(3)} TotalCount {totalResult.TotalCount}");
            Assert.That(row.Number(0), Is.EqualTo(5));
            Assert.That(row.Value(1), Is.EqualTo(stamps.Min()));
            Assert.That(row.Value(2), Is.EqualTo(stamps.Max()));
            Assert.That(row.Number(3), Is.EqualTo(2));
            Assert.That(totalResult.TotalCount, Is.EqualTo(5));

            //Name ごと
            var byName = new AggregateCondition("TStamp") { Condition = where };
            byName.Groups.Add(new ValueGroup { Variable = "Name.Value" });
            byName.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            byName.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Max, Variable = "Stamp.Value" });
            var byNameResult = await _io.AggregateAsync(byName);
            Log("Name ごと: " + string.Join(" / ", byNameResult.Rows.Select(e => $"{e.Key(0)}={e.Value(0)},{e.Value(1)}")));
            Assert.That(byNameResult.Rows.ToDictionary(e => (string)e.Key(0)!, e => e.Number(0)),
                Is.EquivalentTo(new Dictionary<string, decimal?> { [_prefix + "AGG-a"] = 3, [_prefix + "AGG-b"] = 2 }));
            Assert.That(byNameResult.Rows.ToDictionary(e => (string)e.Key(0)!, e => e.Value(1)),
                Is.EquivalentTo(names.Zip(stamps).GroupBy(e => e.First).ToDictionary(g => g.Key, g => (object?)g.Max(e => e.Second))));

            //集計後の条件・並び・上限
            var having = new AggregateCondition("TStamp") { Condition = where };
            having.Groups.Add(new ValueGroup { Variable = "Name.Value" });
            having.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            having.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThan, Value = 2 });
            var havingResult = await _io.AggregateAsync(having);
            Assert.That(havingResult.Rows.Select(e => e.Key(0)), Is.EqualTo(new[] { _prefix + "AGG-a" }), "件数 > 2");

            var top = new AggregateCondition("TStamp") { Condition = where, LimitCount = 1 };
            top.Groups.Add(new ValueGroup { Variable = "Name.Value" });
            top.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            top.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0 });
            var topResult = await _io.AggregateAsync(top);
            Assert.That(topResult.Rows.Select(e => e.Key(0)), Is.EqualTo(new[] { _prefix + "AGG-b" }), "件数の昇順で 1 件");
            Assert.That((topResult.GroupCount, topResult.IsLimited), Is.EqualTo((2, true)));

            var sorted = new AggregateCondition("TStamp") { Condition = where };
            sorted.Groups.Add(new ValueGroup { Variable = "Name.Value" });
            sorted.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            sorted.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0, IsDescending = true });
            Assert.That((await _io.AggregateAsync(sorted)).Rows.Select(e => e.Key(0)), Is.EqualTo(new[] { _prefix + "AGG-b", _prefix + "AGG-a" }), "軸の降順");

            //日付の期間
            foreach (var bucket in new[] { DateBucket.Day, DateBucket.Month, DateBucket.Year })
            {
                var period = new AggregateCondition("TStamp") { Condition = where };
                period.Groups.Add(new DateGroup { Variable = "Stamp.Value", Bucket = bucket });
                period.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
                var periodResult = await _io.AggregateAsync(period);
                DateOnly Start(DateTime t) => bucket switch
                {
                    DateBucket.Day => DateOnly.FromDateTime(t),
                    DateBucket.Month => new DateOnly(t.Year, t.Month, 1),
                    _ => new DateOnly(t.Year, 1, 1),
                };
                var expected = stamps.GroupBy(Start).OrderBy(g => g.Key).Select(g => ((object?)g.Key, (decimal?)g.Count())).ToList();
                Log($"{bucket}: " + string.Join(" / ", periodResult.Rows.Select(e => $"{e.Key(0)}={e.Value(0)}")));
                Assert.That(periodResult.Rows.Select(e => (e.Key(0), e.Number(0))), Is.EqualTo(expected), bucket.ToString());
            }
        }

        // ---------------------------------------------------------------- 9. 自己結合 (リンク・一覧をまたぐ条件)

        [Test]
        public async Task 同じ表へのリンクの表示名とリンク先の列での検索と並びと一覧をまたぐ条件()
        {
            var p1 = await AddAsync(_prefix + "PARENT-1");
            var p2 = await AddAsync(_prefix + "PARENT-2");
            var p3 = await AddAsync(_prefix + "PARENT-3");
            //子の Name に親の主キー (接頭辞が無いので Id を覚えておく)
            var c1 = await AddAsync(p1);
            var c2 = await AddAsync(p1);
            var c3 = await AddAsync(p3);
            var orphan = await AddAsync(_prefix + "ORPHAN");
            var children = new[] { c1, c2, c3, orphan };
            var parents = new[] { p1, p2, p3 };

            //リンクの表示名
            var items = (await ListAsync("TChild", IdIn(children))).ToDictionary(Id);
            Log("子: " + string.Join(" / ", items.Values.Select(e => $"{Id(e)} → {Field<LinkFieldData>(e, "Ref")?.Value} ({Field<LinkFieldData>(e, "Ref")?.DisplayText})")));
            Assert.Multiple(() =>
            {
                Assert.That(Field<LinkFieldData>(items[c1], "Ref")!.Value, Is.EqualTo(p1));
                Assert.That(Field<LinkFieldData>(items[c1], "Ref")!.DisplayText, Is.EqualTo(_prefix + "PARENT-1"));
                Assert.That(Field<LinkFieldData>(items[c3], "Ref")!.DisplayText, Is.EqualTo(_prefix + "PARENT-3"));
                Assert.That(Field<LinkFieldData>(items[orphan], "Ref")!.DisplayText, Is.Null.Or.Empty);
            });

            //リンク先の列での検索と並び
            Assert.That(await IdsAsync("TChild", MultiMatchCondition.And(IdIn(children), Match("Ref.Name.Value", MatchComparison.Equal, Text(_prefix + "PARENT-1")))), Is.EquivalentTo(new[] { c1, c2 }), "リンク先の Name =");
            Assert.That(await IdsAsync("TChild", MultiMatchCondition.And(IdIn(children), Match("Ref.Name.Value", MatchComparison.Like, Text("PARENT-")))), Is.EquivalentTo(new[] { c1, c2, c3 }), "リンク先の Name の部分一致");
            //リンク先が無い行 (orphan) は not の条件にも入らない (SQL の left join の null)
            Assert.That(await IdsAsync("TChild", MultiMatchCondition.And(IdIn(children), Not(Match("Ref.Name.Value", MatchComparison.Like, Text("PARENT-1"))))), Is.EquivalentTo(new[] { c3 }), "not リンク先の Name の部分一致");
            Assert.That(await IdsAsync("TChild", MultiMatchCondition.And(IdIn(children), Match("Ref.Name.Value", MatchComparison.Equal, new NullValue()))), Is.EquivalentTo(new[] { orphan }), "リンク先の Name が空");
            var sorted = await IdsAsync("TChild", IdIn(children), new SortCondition { Variable = "Ref.Name.Value", IsDescending = true }, new SortCondition { Variable = "Id.Value" });
            Log($"リンク先の Name の降順: [{string.Join(", ", sorted.Select(e => e == c1 ? "c1" : e == c2 ? "c2" : e == c3 ? "c3" : "orphan"))}]");
            Assert.That(sorted.Take(3), Is.EqualTo(new[] { c3 }.Concat(new[] { c1, c2 }.OrderBy(e => e, StringComparer.Ordinal))), "リンク先の Name の降順 (空は降順で後)");

            //一覧をまたぐ条件 (exists)
            var byChildId = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(parents), Match("Children.Id.Value", MatchComparison.Equal, Text(c3))));
            var byChildRef = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(parents), Match("Children.Ref.Value", MatchComparison.Equal, Text(p1))));
            var hasChildren = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(parents), Match("Children.Id.Value", MatchComparison.NotEqual, new NullValue())));
            var noChildren = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(parents), Not(Match("Children.Id.Value", MatchComparison.NotEqual, new NullValue()))));
            var containsAll = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(parents), Match("Children.Id.Value", MatchComparison.ContainsAll, MultiTypeValue.Create(new List<string> { c1, c2 }))));
            Assert.Multiple(() =>
            {
                Assert.That(byChildId, Is.EquivalentTo(new[] { p3 }), "子の Id = c3");
                Assert.That(byChildRef, Is.EquivalentTo(new[] { p1 }), "子の Name (リンク) = p1");
                Assert.That(hasChildren, Is.EquivalentTo(new[] { p1, p3 }), "子がある");
                Assert.That(noChildren, Is.EquivalentTo(new[] { p2 }), "子が無い");
                Assert.That(containsAll, Is.EquivalentTo(new[] { p1 }), "子に c1 と c2 の両方");
            });

            //一覧の行に子の一覧を入れて読む
            var withChildren = (await _io.GetListAsync(new SearchCondition("TParent") { Condition = IdIn(parents), SelectFields = new() { "Id", "Name", "Children" } }, 0)).Items.ToDictionary(Id);
            Assert.That(Field<ListFieldData>(withChildren[p1], "Children")!.Children.Select(e => Id(e!)), Is.EquivalentTo(new[] { c1, c2 }));
            Assert.That(Field<ListFieldData>(withChildren[p2], "Children")!.Children, Is.Empty);
        }

        [Test]
        public async Task 集めた値に長い文字があってもリンクの表示名と一覧をまたぐ条件が使える()
        {
            //1 つずつは URL に入る長さ (3000 字) の値が 3 つ。SQL なら長さに関係なく読める
            var parent = await AddAsync(_prefix + "LONGPARENT");
            var child = await AddAsync(parent);
            var longs = new List<string>();
            for (var i = 0; i < 3; i++) longs.Add(await AddAsync(_prefix + $"LONG{i}-" + new string('x', 3000)));
            //長い値をリンク先のキーとして持つ子 (リンク先は無い)
            var refersLong = new List<string>();
            foreach (var id in longs) refersLong.Add(await AddAsync(NameOf((await DetailAsync(id))!)!.Replace("LONG", "REFLONG")));

            _recorder.Clear();
            Exception? linkError = null, existsError = null;
            List<ModuleData>? links = null;
            List<string>? parents = null;
            try
            {
                links = await ListAsync("TChild", IdIn(refersLong.Append(child)));
            }
            catch (Exception e)
            {
                linkError = e;
            }
            try
            {
                parents = await IdsAsync("TParent", MultiMatchCondition.And(IdIn(new[] { parent }), Match("Children.Id.Value", MatchComparison.NotEqual, new NullValue())));
            }
            catch (Exception e)
            {
                existsError = e;
            }
            //この表の行を読むほかのテスト (一覧をまたぐ条件は表の全部の行から値を集める) に長い文字の行が効かないように、ここで消す
            foreach (var id in longs.Concat(refersLong).Append(child).Append(parent)) AssertSucceeded(await DeleteAsync(id));

            Log($"リンクの表示名: {(linkError == null ? links!.Count + " 行" : Describe(linkError))}");
            Log($"一覧をまたぐ条件: {(existsError == null ? string.Join(",", parents!) : Describe(existsError))}");
            foreach (var e in _recorder.Entries.Where(e => !e.Contains(" → 200"))) Log("  " + LiveEnv.Short(e, 400));

            Assert.Multiple(() =>
            {
                Assert.That(linkError, Is.Null, "リンクの表示名");
                Assert.That(existsError, Is.Null, "一覧をまたぐ条件");
            });
            Assert.That(links!.Select(Id), Is.EquivalentTo(refersLong.Append(child)));
            Assert.That(parents, Is.EqualTo(new[] { parent }));
        }

        // ---------------------------------------------------------------- 10. アカウントの確認
        //注意: 誤ったパスワードを送るテスト (ここと「誤ったパスワードの一覧はAuthentication」) を何度も続けて流すと、
        //FileMaker Server が連携用のアカウント (CLB_FILEMAKER_TEST_USER) を一時的にロックする (401 / error 214。正しいパスワードも通らない)

        [Test]
        public async Task アカウントの確認()
        {
            var ok = await _connection.VerifyAccountAsync(LiveEnv.User, _password);
            var wrong = await _connection.VerifyAccountAsync(LiveEnv.User, "wrong-" + Guid.NewGuid().ToString("N"));
            var nobody = await _connection.VerifyAccountAsync("clblive_no_such_account_" + Guid.NewGuid().ToString("N")[..8], "x-" + Guid.NewGuid().ToString("N"));
            var emptyName = await _connection.VerifyAccountAsync("", _password);
            var emptyPassword = await _connection.VerifyAccountAsync(LiveEnv.User, "");
            var upper = await _connection.VerifyAccountAsync(LiveEnv.User.ToUpperInvariant(), _password);

            foreach (var (label, r) in new[] { ("正しい", ok), ("誤ったパスワード", wrong), ("無いアカウント", nobody), ("空の名前", emptyName), ("空のパスワード", emptyPassword), ("名前を大文字", upper) })
                Log($"{label}: {r.Status} アカウント={r.AccountName} メッセージ={r.Message}");
            Assert.Multiple(() =>
            {
                Assert.That(ok.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(wrong.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That(nobody.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That(emptyName.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That(emptyPassword.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
            });
            Assert.That(string.Join("|", new[] { ok, wrong, nobody, emptyName, emptyPassword, upper }.Select(e => e.Message + e.AccountName)), Does.Not.Contain(_password));
        }

        // ---------------------------------------------------------------- 11. エラーの分類

        static FileMakerException? FindFileMakerException(Exception? e)
        {
            for (; e != null; e = e.InnerException) if (e is FileMakerException fm) return fm;
            return null;
        }

        static string Describe(Exception e)
        {
            var fm = FindFileMakerException(e);
            return fm == null ? $"{e.GetType().Name}: {e.Message}" : $"FileMakerException Kind={fm.Kind} Status={(int?)fm.StatusCode} Code={fm.ErrorCode} Message={LiveEnv.Short(fm.Message, 300)}";
        }

        [Test]
        public void 誤ったパスワードの一覧はAuthentication()
        {
            var (_, io) = Create(e => e.Password = "wrong-" + Guid.NewGuid().ToString("N"));
            var ex = Assert.CatchAsync(() => io.GetListAsync(new SearchCondition("T") { LimitCount = 1 }, 0));
            Log(Describe(ex!));
            Assert.That(FindFileMakerException(ex)?.Kind, Is.EqualTo(FileMakerErrorKind.Authentication));
            Assert.That(ex!.ToString(), Does.Not.Contain(_password));
        }

        [Test]
        public void 無いデータベースはNotFound()
        {
            var (_, io) = Create(e => e.Database = "CLBLIVE_NoSuchDatabase");
            var ex = Assert.CatchAsync(() => io.GetListAsync(new SearchCondition("T") { LimitCount = 1 }, 0));
            Log(Describe(ex!));
            Assert.That(FindFileMakerException(ex)?.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
        }

        [Test]
        public void 無い表はNotFound()
        {
            var ex = Assert.CatchAsync(() => _io.GetListAsync(new SearchCondition("TMissingTable") { LimitCount = 1 }, 0));
            Log(Describe(ex!));
            Assert.That(FindFileMakerException(ex)?.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
        }

        [Test]
        public void 無い列は要求を送らずにエラー()
        {
            _recorder.Clear();
            var ex = Assert.CatchAsync(() => _io.GetListAsync(new SearchCondition("TMissingColumn") { LimitCount = 1 }, 0));
            Log(Describe(ex!));
            Log("送った要求: " + string.Join(" / ", _recorder.Entries.Select(e => LiveEnv.Short(e, 200))));
            Assert.That(FindFileMakerException(ex), Is.Not.Null);
            Assert.That(_recorder.Entries.Where(e => !e.Contains("$metadata")), Is.Empty);
        }

        // ---------------------------------------------------------------- 12. 読み取り専用の列

        [Test]
        public async Task 読み取り専用の列は空なら送らずに作れて値を書こうとすると送らずにエラー()
        {
            _recorder.Clear();
            var id = await AddAsync(_prefix + "RO-1", "TReadOnly", e => e.Fields["Author"] = new TextFieldData { Value = null });
            var post = _recorder.Entries.Single(e => e.StartsWith("POST", StringComparison.Ordinal));
            Log("作成の要求: " + post);
            Assert.That(post, Does.Not.Contain(CreatorColumn + "\""));
            var read = (await DetailAsync(id, "TReadOnly"))!;
            Log($"作成者 = {Field<TextFieldData>(read, "Author")?.Value}");
            Assert.That(Field<TextFieldData>(read, "Author")?.Value, Is.EqualTo(LiveEnv.User));

            //変えていない読み取り専用の列はあっても更新できる (本体は変わった項目だけを送る)
            _recorder.Clear();
            AssertSucceeded(await UpdateAsync(id, _prefix + "RO-1b", "TReadOnly"));
            Log("更新の要求: " + string.Join(" / ", _recorder.Entries.Where(e => e.StartsWith("PATCH", StringComparison.Ordinal))));
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "RO-1b"));

            //値を書こうとすると送らずにエラー
            _recorder.Clear();
            var add = await TryAddAsync(_prefix + "RO-2", "TReadOnly", e => e.Fields["Author"] = new TextFieldData { Value = "someone" });
            var update = await UpdateAsync(id, _prefix + "RO-1c", "TReadOnly", e => e.Fields["Author"] = new TextFieldData { Value = "someone" });
            Log($"作成者を書く作成: {add.ExceptionMessage} / 更新: {update.ExceptionMessage}");
            Assert.That(add.ExceptionMessage, Does.Contain("read-only"));
            Assert.That(update.ExceptionMessage, Does.Contain("read-only"));
            Assert.That(_recorder.Entries.Where(e => e.StartsWith("POST", StringComparison.Ordinal) || e.StartsWith("PATCH", StringComparison.Ordinal)), Is.Empty);
            Assert.That(await IdsAsync("T", Match("Name.Value", MatchComparison.Equal, Text(_prefix + "RO-2"))), Is.Empty);
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "RO-1b"));
        }

        // ---------------------------------------------------------------- 13. 定義のファイルの更新

        [Test]
        public async Task 定義のファイルを実物から更新できる()
        {
            var directory = Path.Combine(Path.GetTempPath(), "clblive-metadata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                _recorder.Clear();
                await FileMakerMetadataFile.UpdateAsync(_connection, directory);
                foreach (var e in _recorder.Entries) Log("要求: " + LiveEnv.Short(e, 400));

                var bytes = DesignDataFileManager.ReadProjectServerFile(directory, "filemaker." + TestConnections.DataSourceName + ".metadata.json");
                Assert.That(bytes, Is.Not.Null);
                var json = System.Text.Encoding.UTF8.GetString(bytes!);
                Log("ファイル: " + LiveEnv.Short(json, 3000));
                using (var doc = JsonDocument.Parse(json))
                {
                    var hasValueLists = doc.RootElement.TryGetProperty("ValueLists", out var lists) && lists.ValueKind == JsonValueKind.Array;
                    Log($"値一覧: {(hasValueLists ? lists.GetArrayLength() + " 個" : "無し")}");
                }

                //更新したファイルから定義を読む (FileMaker の $metadata を読まない)
                var connector = new FileMakerConnector(_connection, FileMakerMetadataFile.FromProject(directory));
                var def = await connector.GetTableDefinitionAsync(Table);
                Assert.That(def, Is.Not.Null);
                Assert.That(def!.Columns.Select(e => e.Name), Is.SupersetOf(new[] { KeyColumn, StampColumn, CreatorColumn, NameColumn }));
                var io = new ModuleDataIO(CreateDesign(), new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { connector } }, null!);
                var id = await AddAsync(_prefix + "META-1");
                var found = (await io.GetListAsync(new SearchCondition("T") { Condition = Match("Id.Value", MatchComparison.Equal, Text(id)) }, 0)).Items.Select(Id).ToList();
                Assert.That(found, Is.EqualTo(new[] { id }));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        // ---------------------------------------------------------------- 14. 条件つきの更新 (楽観ロック・論理削除の形)

        //表に版の数字の列が無いので、Name を条件 (Where) と版 (ExpectedVersion。文字の版) に使い、コネクターを直接呼ぶ
        static ConnectorUpdateCommand ConditionalUpdate(string id, string? newName, string? whereName = null, bool hasVersion = false, string? expectedName = null) => new()
        {
            TableName = Table,
            Key = new() { new ConnectorColumnValue { ColumnName = KeyColumn, Value = id } },
            Values = new() { new ConnectorColumnValue { ColumnName = NameColumn, Value = newName } },
            Where = whereName == null ? null : new ConnectorCompareCondition { Column = new() { Name = NameColumn }, Comparison = ConnectorComparison.Equal, Value = whereName },
            ExpectedVersion = hasVersion ? new ConnectorColumnValue { ColumnName = NameColumn, Value = expectedName } : null,
        };

        List<string> Patches() => _recorder.Entries.Where(e => e.StartsWith("PATCH", StringComparison.Ordinal)).ToList();

        //条件つきの更新は $count を送らず、条件つきの PATCH {表}?$filter=... 1 回 (If-Match なし)
        void AssertOneConditionalPatch(string label)
        {
            var entries = _recorder.Entries;
            foreach (var e in entries) Log($"{label}: {LiveEnv.Short(e, 500)}");
            var patch = entries.Single();
            Assert.That(patch, Does.StartWith($"PATCH {LiveEnv.Host}"));
            Assert.That(patch, Does.Contain($"/{Table}?$filter="));
            Assert.That(patch, Does.Not.Contain("/$count"));
            Assert.That(patch, Does.Not.Contain("If-Match"));
        }

        async Task<long> CountByKeyAsync(string id)
            => await _connection.ReadCountAsync(_connection.TableUrl(Table) + "/$count?$filter=" + Uri.EscapeDataString($"\"{KeyColumn}\" eq '{id}'"));

        [Test]
        public async Task 条件つきの更新は条件に合えば書き合わなければ書かず無いキーでは行を作らない()
        {
            var id = await AddAsync(_prefix + "COND-1");

            //合う
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(id, _prefix + "COND-1b", whereName: _prefix + "COND-1"))).IsUpdated, Is.True);
            AssertOneConditionalPatch("合う");
            Assert.That(Patches().Single(), Does.Contain("[fmodata.affected_rows: 1]"));
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "COND-1b"));

            //合わない (前の値の条件)
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(id, _prefix + "COND-1c", whereName: _prefix + "COND-1"))).IsUpdated, Is.False);
            AssertOneConditionalPatch("合わない");
            Assert.That(Patches().Single(), Does.Contain("[fmodata.affected_rows: 0]"));
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "COND-1b"));

            //無いキー + 条件 (条件は今の行の値に合う) → 0 件で、行は作られない
            var missing = Guid.NewGuid().ToString().ToUpperInvariant();
            _created.Add(missing);
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(missing, _prefix + "COND-GHOST", whereName: _prefix + "COND-1b"))).IsUpdated, Is.False);
            AssertOneConditionalPatch("無いキー");
            Assert.That(await CountByKeyAsync(missing), Is.EqualTo(0));
            Assert.That(await IdsAsync("T", Match("Name.Value", MatchComparison.Equal, Text(_prefix + "COND-GHOST"))), Is.Empty);
            //条件に合った別の行 (同じ値を持つ自分の行) も変わらない
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "COND-1b"));
        }

        [Test]
        public async Task 文字の列を版にした楽観ロックは版が合うときだけ書く()
        {
            var id = await AddAsync(_prefix + "VER-1");

            //版が合う
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(id, _prefix + "VER-2", hasVersion: true, expectedName: _prefix + "VER-1"))).IsUpdated, Is.True);
            AssertOneConditionalPatch("版が合う");
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "VER-2"));

            //版が古い
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(id, _prefix + "VER-3", hasVersion: true, expectedName: _prefix + "VER-1"))).IsUpdated, Is.False);
            AssertOneConditionalPatch("版が古い");
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "VER-2"));

            //版が null (= 列が空) は、値のある行には合わない
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(id, _prefix + "VER-3", hasVersion: true, expectedName: null))).IsUpdated, Is.False);
            AssertOneConditionalPatch("版が null・値のある行");
            Assert.That(Patches().Single(), Does.Contain($"\"{KeyColumn}\" eq '{id}') and (\"Name\" eq null)"));
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "VER-2"));

            //版と条件の両方
            _recorder.Clear();
            var both = ConditionalUpdate(id, _prefix + "VER-4", whereName: _prefix + "VER-2", hasVersion: true, expectedName: _prefix + "VER-2");
            Assert.That((await _connector.UpdateAsync(both)).IsUpdated, Is.True);
            AssertOneConditionalPatch("版と条件");
            Assert.That(NameOf((await DetailAsync(id))!), Is.EqualTo(_prefix + "VER-4"));

            //版が null (= 列が空) は、空の行に合う
            var empty = await AddAsync(null);
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(empty, _prefix + "VER-NULL", hasVersion: true, expectedName: null))).IsUpdated, Is.True);
            AssertOneConditionalPatch("版が null・空の行");
            Assert.That(NameOf((await DetailAsync(empty))!), Is.EqualTo(_prefix + "VER-NULL"));
            //もう空でない
            _recorder.Clear();
            Assert.That((await _connector.UpdateAsync(ConditionalUpdate(empty, _prefix + "VER-NULL2", hasVersion: true, expectedName: null))).IsUpdated, Is.False);
            Assert.That(NameOf((await DetailAsync(empty))!), Is.EqualTo(_prefix + "VER-NULL"));
        }

        [Test]
        public async Task 記号と日本語を含む値の条件と版でも条件つきの更新が効く()
        {
            var failures = new List<string>();
            var createdHere = new List<string>();
            for (var i = 0; i < SpecialTexts.Length; i++)
            {
                var (label, text) = SpecialTexts[i];
                var name = $"{_prefix}U{i:00}-{text}";
                try
                {
                    var id = await AddAsync(name);
                    createdHere.Add(id);

                    //条件 (Where) が合う → 書く
                    if (!(await _connector.UpdateAsync(ConditionalUpdate(id, name + "-b", whereName: name))).IsUpdated) failures.Add($"{label}: 合う条件で書けない");
                    else if (NameOf((await DetailAsync(id))!) != name + "-b") failures.Add($"{label}: 合う条件で書いた値が違う");
                    //前の値の条件 → 書かない
                    if ((await _connector.UpdateAsync(ConditionalUpdate(id, name + "-x", whereName: name))).IsUpdated) failures.Add($"{label}: 前の値の条件で書けてしまう");
                    //版 (ExpectedVersion) が合う → 書く・古い → 書かない
                    if (!(await _connector.UpdateAsync(ConditionalUpdate(id, name + "-c", hasVersion: true, expectedName: name + "-b"))).IsUpdated) failures.Add($"{label}: 合う版で書けない");
                    if ((await _connector.UpdateAsync(ConditionalUpdate(id, name + "-x", hasVersion: true, expectedName: name + "-b"))).IsUpdated) failures.Add($"{label}: 古い版で書けてしまう");
                    var read = NameOf((await DetailAsync(id))!);
                    if (read != name + "-c") failures.Add($"{label}: 最後の値が違う {Show(read)}");
                }
                catch (Exception e)
                {
                    failures.Add($"{label}: 例外 {e.GetType().Name}: {LiveEnv.Short(e.Message, 300)}");
                }
            }

            foreach (var id in createdHere) AssertSucceeded(await DeleteAsync(id));

            foreach (var f in failures) Log("失敗: " + f);
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }
    }
}
