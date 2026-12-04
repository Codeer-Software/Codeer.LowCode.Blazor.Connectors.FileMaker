using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、スクリプト (名前で呼ぶ処理)・ログインの確認 (VerifyAccountAsync)・値一覧を確かめる。
    /// 架空のアカウントのパスワードは環境変数で渡す (無ければそのテストは飛ばす):
    /// CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD・CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD・CLB_FILEMAKER_TEST_PARTIAL_PASSWORD・CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD・CLB_FILEMAKER_TEST_INACTIVE_PASSWORD。
    /// 誤ったパスワードは clb_test には送らない (アカウントがロックされる)。存在しないアカウントは 1 回だけ送る。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveScriptAccountTest
    {
        const string GuestDatabase = "CLBFileMakerGuest";

        LiveSchema _live = null!;

        [OneTimeSetUp]
        public void Start() => _live = LiveSchema.Start();

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_live != null) await _live.DisposeAsync();
        }

        static string RequirePassword(string variable)
        {
            var password = LiveEnv.Env(variable);
            if (password == null) Assert.Ignore(variable + " がない");
            return password!;
        }

        static void Log(string title, FileMakerAccountResult result)
            => LiveEnv.Log($"{title}: {result.Status} / アカウント {result.AccountName} / 権限セット {result.PrivilegeSetName} / {result.Message}");

        static async Task<(ConnectorProcedureResult? Result, FileMakerException? Error, TimeSpan Elapsed)> CallAsync(FileMakerConnector connector, string name, params (string Name, object? Value)[] arguments)
        {
            var watch = Stopwatch.StartNew();
            var call = new ConnectorProcedureCall { Name = name, OutputNames = new() { "out" } };
            call.Arguments.AddRange(arguments.Select(e => new ConnectorProcedureArgument { Name = e.Name, Value = e.Value }));
            try
            {
                var result = await connector.CallProcedureAsync(call);
                LiveEnv.Log($"{name}: 戻り値 {(result.ReturnValue == null ? "null" : $"\"{result.ReturnValue}\"")} / 出力 {string.Join(",", result.OutputValues)} ({watch.Elapsed.TotalSeconds:F1} 秒)");
                return (result, null, watch.Elapsed);
            }
            catch (FileMakerException e)
            {
                LiveEnv.Log($"{name}: 例外 {e.Kind} HTTP {(int?)e.StatusCode} FileMaker {e.ErrorCode} / {e.Message} ({watch.Elapsed.TotalSeconds:F1} 秒)");
                return (null, e, watch.Elapsed);
            }
        }

        // ---------------------------------------------------------------- スクリプト

        [Test]
        public async Task 二つ以上の引数はJSONのオブジェクトで渡る()
        {
            var (result, error, _) = await CallAsync(_live.Connector, "EchoJson", ("a", "一"), ("b", "two"));
            _live.DumpRequests("EchoJson");
            Assert.That(error, Is.Null);
            using var json = JsonDocument.Parse((string)result!.ReturnValue!);
            Assert.Multiple(() =>
            {
                Assert.That(json.RootElement.GetProperty("a").GetString(), Is.EqualTo("一"));
                Assert.That(json.RootElement.GetProperty("b").GetString(), Is.EqualTo("two"));
                Assert.That(result.OutputValues, Is.EqualTo(new object?[] { result.ReturnValue }));
            });
        }

        [Test]
        public async Task 引数の型ごとの渡り方()
        {
            var (result, error, _) = await CallAsync(_live.Connector, "EchoJson",
                ("a", 12.50m), ("b", true), ("date", new DateOnly(2026, 1, 2)), ("time", new TimeOnly(9, 8, 7)), ("stamp", new DateTime(2026, 1, 2, 3, 4, 5)), ("none", null), ("text", "\"引用\" & <記号>\n改行"));
            _live.DumpRequests("引数の型");
            Assert.That(error, Is.Null);
            using var json = JsonDocument.Parse((string)result!.ReturnValue!);
            var raw = json.RootElement.TryGetProperty("raw", out var r) ? r.GetString() : null;
            LiveEnv.Log("スクリプトが受け取った引数: " + raw);
            Assert.That(raw, Is.Not.Null);
            using var received = JsonDocument.Parse(raw!);
            Assert.Multiple(() =>
            {
                Assert.That(received.RootElement.GetProperty("a").GetRawText(), Is.EqualTo("12.5"));
                Assert.That(received.RootElement.GetProperty("b").GetRawText(), Is.EqualTo("1"));
                Assert.That(received.RootElement.GetProperty("date").GetString(), Is.EqualTo("2026-01-02"));
                Assert.That(received.RootElement.GetProperty("none").ValueKind, Is.EqualTo(JsonValueKind.Null));
                Assert.That(received.RootElement.GetProperty("text").GetString(), Is.EqualTo("\"引用\" & <記号>\n改行"));
            });
        }

        [Test]
        public async Task 結果を返さないスクリプトと数値を返すスクリプト()
        {
            var none = await CallAsync(_live.Connector, "NoResult");
            var number = await CallAsync(_live.Connector, "NumberResult");
            _live.DumpRequests("NoResult / NumberResult");
            Assert.Multiple(() =>
            {
                Assert.That(none.Error, Is.Null);
                Assert.That(none.Result?.ReturnValue, Is.Null, "NoResult の戻り値");
                Assert.That(number.Error, Is.Null);
                Assert.That(number.Result?.ReturnValue, Is.EqualTo("12345.678"), "NumberResult の戻り値");
            });
        }

        [Test]
        public async Task 時間のかかるスクリプトと接続の待ち時間()
        {
            //待ち時間 (TimeoutSeconds) 内に終わる
            var within = await CallAsync(_live.Connector, "Slow", ("seconds", 3));
            //待ち時間を超える (5 秒の待ち時間で 8 秒のスクリプト)。結果が分からない = WriteResultUnknown
            var slowConnection = _live.NewConnection(s => s.TimeoutSeconds = 5);
            var over = await CallAsync(new FileMakerConnector(slowConnection), "Slow", ("seconds", 8));
            _live.DumpRequests("Slow");
            Assert.Multiple(() =>
            {
                Assert.That(within.Error, Is.Null);
                Assert.That(within.Result?.ReturnValue, Is.EqualTo("done"));
                Assert.That(within.Elapsed, Is.GreaterThan(TimeSpan.FromSeconds(2.5)));
                Assert.That(over.Error?.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
                Assert.That(over.Elapsed, Is.LessThan(TimeSpan.FromSeconds(7.5)));
            });
            //待ちを打ち切った後もサーバーではスクリプトが終わるまで動く。次のテストに影響しないよう終わるのを待つ
            await Task.Delay(TimeSpan.FromSeconds(4));
        }

        [Test]
        public async Task 日本語と記号の名前のスクリプト()
        {
            var (result, error, _) = await CallAsync(_live.Connector, "日本語 スクリプト (記号&付き)");
            _live.DumpRequests("日本語のスクリプト名");
            //期待 (モック・コネクターの想定): 名前で呼べる
            Assert.That(error, Is.Null);
            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public async Task 無いスクリプト()
        {
            var (_, error, _) = await CallAsync(_live.Connector, "CLB無いスクリプト");
            _live.DumpRequests("無いスクリプト");
            Assert.That(error, Is.Not.Null);
        }

        // ---------------------------------------------------------------- ログインの確認

        [Test]
        public async Task 確認用のスクリプトを実行できないアカウント()
        {
            var password = RequirePassword("CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD");
            var withScript = await _live.Connection.VerifyAccountAsync("noscript@example.com", password, "CLBIdentity");
            Log("noscript (CLBIdentity あり)", withScript);
            var without = await _live.Connection.VerifyAccountAsync("noscript@example.com", password);
            Log("noscript (CLBIdentity なし)", without);
            var procedure = await CallAsync(new FileMakerConnector(_live.NewConnection(user: "noscript@example.com", password: password)), "NoResult");
            _live.DumpRequests("noscript");
            Assert.Multiple(() =>
            {
                Assert.That(withScript.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
                Assert.That(withScript.Message, Does.Contain("error 9"));
                Assert.That(without.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(procedure.Error?.ErrorCode, Is.EqualTo("9"), "スクリプトの権限が無い接続で名前で呼ぶ処理");
            });
        }

        [TestCase("novaluelist@example.com", "CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD")]
        [TestCase("partial@example.com", "CLB_FILEMAKER_TEST_PARTIAL_PASSWORD")]
        public async Task 権限を絞ったアカウント(string account, string variable)
        {
            var password = RequirePassword(variable);
            var without = await _live.Connection.VerifyAccountAsync(account, password);
            Log($"{account} (CLBIdentity なし)", without);
            var with = await _live.Connection.VerifyAccountAsync(account, password, "CLBIdentity");
            Log($"{account} (CLBIdentity あり)", with);
            _live.DumpRequests(account);
            Assert.Multiple(() =>
            {
                Assert.That(without.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(without.AccountName, Is.EqualTo(account));
                Assert.That(with.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(with.AccountName, Is.EqualTo(account));
            });
        }

        [Test]
        public async Task 一部の列と行だけ見えるアカウントで読む()
        {
            var password = RequirePassword("CLB_FILEMAKER_TEST_PARTIAL_PASSWORD");
            var connection = _live.NewConnection(user: "partial@example.com", password: password);
            var connector = new FileMakerConnector(connection);
            var tables = await connector.GetTableDefinitionsAsync();
            LiveEnv.Log("partial の表: " + string.Join(",", tables.Select(e => e.Name)));
            var customers = tables.FirstOrDefault(e => e.Name == "Customers");
            LiveEnv.Log("partial の Customers の列: " + string.Join(",", customers?.Columns.Select(e => e.Name) ?? Array.Empty<string>()));
            Exception? creditError = null;
            try
            {
                await connector.SelectAsync(new ConnectorSelectQuery
                {
                    Source = new() { TableName = "Customers" },
                    Columns = new() { new() { Name = "CustomerID" }, new() { Name = "CreditLimit" } },
                    Limit = 3,
                });
            }
            catch (Exception e)
            {
                creditError = e;
            }
            var fm = creditError as FileMakerException;
            LiveEnv.Log($"partial で CreditLimit を読む: {creditError?.GetType().Name} {fm?.Kind} HTTP {(int?)fm?.StatusCode} FileMaker {fm?.ErrorCode} / {creditError?.Message}");
            var rows = await connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Customers" },
                Columns = new() { new() { Name = "CustomerID" }, new() { Name = "Status" } },
            });
            LiveEnv.Log($"partial で読める行: {rows.Rows.Count} 行 / 状態 {string.Join(",", rows.Rows.Select(e => e[1]).Distinct())}");
            _live.DumpRequests("partial");
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "Customers" }));
        }

        /// <summary>
        /// 既知の制限: パスワードが空のアカウントでは FileMaker のアカウントでログインできない。
        /// 実物は空のパスワードの Basic 認証を通す (200) が、コネクターは空のパスワードを送らずに InvalidCredentials にする。
        /// </summary>
        [Test]
        public async Task 既知の制限_空のパスワードのアカウントはログインできずコネクターは送らない()
        {
            var raw = await _live.SendAsync(HttpMethod.Get, "$metadata", account: ("emptypw@example.com", string.Empty));
            _live.Recorder.Clear();
            var result = await _live.Connection.VerifyAccountAsync("emptypw@example.com", string.Empty);
            Log("emptypw", result);
            Assert.Multiple(() =>
            {
                Assert.That(raw.Status, Is.EqualTo(200), "実物: 空のパスワードで通る");
                Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials), "コネクター");
                Assert.That(_live.Recorder.Entries, Is.Empty, "コネクターは要求を送らない");
            });
        }

        [TestCase("MixedCase@Example.com")]
        [TestCase("mixedcase@example.com")]
        [TestCase("MIXEDCASE@EXAMPLE.COM")]
        public async Task 大文字と小文字の違うアカウント名(string account)
        {
            var password = RequirePassword("CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD");
            var without = await _live.Connection.VerifyAccountAsync(account, password);
            Log($"{account} (CLBIdentity なし)", without);
            var with = await _live.Connection.VerifyAccountAsync(account, password, "CLBIdentity");
            Log($"{account} (CLBIdentity あり)", with);
            _live.DumpRequests(account);
            Assert.Multiple(() =>
            {
                //モックはアカウント名の大文字と小文字を区別しない
                Assert.That(without.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(with.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
                Assert.That(with.AccountName, Is.EqualTo("MixedCase@Example.com"), "確認用のスクリプトが返す名前");
            });
        }

        [Test]
        public async Task 無効にしたアカウント()
        {
            var password = RequirePassword("CLB_FILEMAKER_TEST_INACTIVE_PASSWORD");
            var result = await _live.Connection.VerifyAccountAsync("inactive@example.com", password, "CLBIdentity");
            Log("inactive", result);
            _live.DumpRequests("inactive");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
        }

        [Test]
        public async Task 存在しないアカウントは一回だけ()
        {
            var result = await _live.Connection.VerifyAccountAsync("clb-nobody-" + _live.Run + "@example.com", "dummy-" + _live.Run);
            Log("存在しないアカウント", result);
            _live.DumpRequests("存在しないアカウント");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
        }

        [Test]
        public async Task ゲストが有効なファイルでのログインの確認()
        {
            var guest = _live.NewConnection(database: GuestDatabase, recorder: _live.Recorder);
            //存在しないアカウント・パスワード違い (clb_test 以外の架空の名前)・空の名前のどれもゲストとして成功にしない
            var nobody = await guest.VerifyAccountAsync("clb-guest-nobody-" + _live.Run + "@example.com", "dummy-" + _live.Run, "CLBIdentity");
            Log("ゲスト: 存在しないアカウント", nobody);
            var wrong = await guest.VerifyAccountAsync("taro.yamada@example.com", "wrong-" + _live.Run);
            Log("ゲスト: 架空の名前でパスワード違い", wrong);
            var empty = await guest.VerifyAccountAsync(string.Empty, "dummy");
            Log("ゲスト: 空の名前", empty);
            var self = await guest.VerifyAccountAsync(LiveEnv.User, _live.Password, "CLBIdentity");
            Log("ゲスト: clb_test", self);
            _live.DumpRequests("ゲスト");
            Assert.Multiple(() =>
            {
                Assert.That(nobody.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That(wrong.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That(empty.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
                Assert.That((self.Status, self.AccountName), Is.EqualTo((FileMakerAccountStatus.Succeeded, LiveEnv.User)));
            });
        }

        // ---------------------------------------------------------------- 値一覧

        [Test]
        public async Task 値一覧を読む()
        {
            var lists = await _live.Connection.ReadValueListsAsync();
            _live.DumpRequests("値一覧");
            Assert.That(lists, Is.Not.Null);
            foreach (var list in lists!) LiveEnv.Log($"値一覧 {list.Name}: {string.Join(" / ", list.Values.Select(e => e.DisplayText == null ? e.Value : $"{e.Value}={e.DisplayText}"))}");
            var names = lists.Select(e => e.Name).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(names, Does.Contain("ステータス表示名のみ"));
                Assert.That(names, Does.Contain("空の値一覧"));
                Assert.That(lists.FirstOrDefault(e => e.Name == "ステータス表示名のみ")?.Values.Count, Is.EqualTo(3));
                Assert.That(lists.FirstOrDefault(e => e.Name == "空の値一覧")?.Values, Is.Empty);
                //期待 (コネクターの想定): 名前に / ( ) を含む値一覧も読める
                Assert.That(lists.FirstOrDefault(e => e.Name == "区分 A/B (テスト)")?.Values.Select(e => e.Value), Is.EqualTo(new[] { "A", "B", "C & D", "E/F" }), "区分 A/B (テスト)");
            });
        }

        [Test]
        public async Task メタデータのファイルに値一覧を入れる()
        {
            var directory = Path.Combine(Path.GetTempPath(), "clb-fm-metadata-" + _live.Run);
            Directory.CreateDirectory(directory);
            try
            {
                await FileMakerMetadataFile.UpdateAsync(_live.Connection, directory);
                var file = Directory.GetFiles(directory, "*.metadata.json", SearchOption.AllDirectories).Single();
                var text = await File.ReadAllTextAsync(file, Encoding.UTF8);
                using var json = JsonDocument.Parse(text);
                var root = json.RootElement;
                LiveEnv.Log($"メタデータのファイル {Path.GetFileName(file)}: {text.Length} 文字");
                var listNames = Find(root, "ValueLists").EnumerateArray().Select(e => Find(e, "Name").GetString()).ToList();
                LiveEnv.Log("値一覧: " + string.Join(",", listNames));
                var validations = Find(root, "Tables").EnumerateArray().First(e => Find(e, "Name").GetString() == "Validations");
                var kubun = Find(validations, "Columns").EnumerateArray().First(e => Find(e, "Name").GetString() == "Kubun");
                LiveEnv.Log("Validations.Kubun: " + kubun.GetRawText());
                var customers = Find(root, "Tables").EnumerateArray().First(e => Find(e, "Name").GetString() == "Customers");
                LiveEnv.Log("Customers の列: " + string.Join(" ", Find(customers, "Columns").EnumerateArray().Select(e => e.GetRawText())));
                Assert.Multiple(() =>
                {
                    Assert.That(Find(kubun, "ValueList").GetString(), Is.EqualTo("区分 A/B (テスト)"), "列から値一覧への結び付き");
                    Assert.That(listNames, Does.Contain("区分 A/B (テスト)"), "結び付いた値一覧の中身がファイルにある");
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        //JSON の名前の大文字小文字を問わずに取る (シリアライズの規則に依らない)
        static JsonElement Find(JsonElement element, string name)
            => element.EnumerateObject().First(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

        [Test]
        public async Task 値一覧を読めないアカウントでは空()
        {
            var password = RequirePassword("CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD");
            var recorder = new RecordingHandler(LiveEnv.CreateHandler());
            var connection = _live.NewConnection(recorder: recorder, user: "novaluelist@example.com", password: password);
            var lists = await connection.ReadValueListsAsync();
            foreach (var entry in recorder.Entries) LiveEnv.Log(entry);
            LiveEnv.Log(lists == null ? "値一覧: null (読めない)" : $"値一覧: {lists.Count} 件");
            Assert.That(lists, Is.Null.Or.Empty);
        }
    }
}
