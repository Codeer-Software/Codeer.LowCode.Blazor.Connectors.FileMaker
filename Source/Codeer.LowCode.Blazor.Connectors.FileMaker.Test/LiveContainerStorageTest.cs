using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、オブジェクトフィールドの保存方法 (表 Attachments の 埋め込み / 外部保存 (オープン) / 外部保存セキュア) ごとの
    /// 書き込み (コネクターの更新・作成) と読み出し ($value) を確かめる。期待はモックの動き (書いた中身・ファイル名・種類がそのまま返る・消すと空。
    /// 種類を指定しないテキストは、コネクターが application/octet-stream を付けて送り、実物は text/plain で保存する)。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveContainerStorageTest
    {
        static readonly string[] Columns = { "埋め込み", "外部保存", "外部保存セキュア" };
        static readonly byte[] Gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[]/Count 0>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");
        static readonly byte[] Text = Encoding.UTF8.GetBytes("CLB FileMaker 添付 テキスト\r\n2 行目");

        LiveSchema _live = null!;
        int _serial;

        [OneTimeSetUp]
        public void Start() => _live = LiveSchema.Start(s => s.TimeoutSeconds = 300);

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_live != null) await _live.DisposeAsync();
        }

        async Task<string> NewRowAsync()
        {
            var id = $"CLBA{_live.Run}-{Interlocked.Increment(ref _serial)}";
            await _live.SeedAsync("Attachments", LiveSchema.Text(id), new Dictionary<string, object?> { ["AttachmentID"] = id, ["Title"] = "保存方法の確認" });
            return id;
        }

        static string Change(string name, string? contentType, byte[] content)
        {
            var change = new Dictionary<string, string> { ["Name"] = name, ["Base64"] = Convert.ToBase64String(content) };
            if (contentType != null) change["ContentType"] = contentType;
            return JsonSerializer.Serialize(change);
        }

        async Task<bool> WriteAsync(string id, params (string Column, string Value)[] values)
            => (await _live.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Attachments",
                Key = new() { new() { ColumnName = "AttachmentID", Value = id } },
                Values = values.Select(e => new ConnectorColumnValue { ColumnName = e.Column, Value = e.Value }).ToList(),
            })).IsUpdated;

        Task<FileMakerConnection.ContainerContent?> ReadAsync(string id, string column) => _live.Connection.ReadContainerAsync("Attachments", LiveSchema.Text(id), column);

        static void Log(string title, FileMakerConnection.ContainerContent? read)
            => LiveEnv.Log(read == null ? $"{title}: ファイルなし" : $"{title}: {read.Content.Length} バイト・種類 {read.ContentType}・名前 {read.FileName}");

        [Test]
        public async Task メタデータの型()
        {
            var definition = await _live.Connector.GetDefinitionAsync("Attachments");
            foreach (var column in definition.Columns) LiveEnv.Log($"{column.Name}: {column.Kind} 読み取り専用 {column.IsReadOnly}");
            Assert.That(Columns.Select(e => definition.FindColumn(e)?.Kind), Is.All.EqualTo(FileMakerColumnKind.Container));
        }

        static IEnumerable<TestCaseData> Payloads()
        {
            foreach (var column in Columns)
            {
                yield return new TestCaseData(column, "text", "text/plain").SetArgDisplayNames(column, "テキスト", "種類あり");
                yield return new TestCaseData(column, "text", null).SetArgDisplayNames(column, "テキスト", "種類なし");
                yield return new TestCaseData(column, "gif", "image/gif").SetArgDisplayNames(column, "GIF", "種類あり");
                yield return new TestCaseData(column, "gif", null).SetArgDisplayNames(column, "GIF", "種類なし");
                yield return new TestCaseData(column, "pdf", "application/pdf").SetArgDisplayNames(column, "PDF", "種類あり");
                yield return new TestCaseData(column, "pdf", null).SetArgDisplayNames(column, "PDF", "種類なし");
            }
        }

        [TestCaseSource(nameof(Payloads))]
        public async Task 往復と消す(string column, string kind, string? contentType)
        {
            var (content, name, expectedType) = kind switch
            {
                "text" => (Text, "メモ.txt", contentType ?? "text/plain"),
                "gif" => (Gif, "pixel.gif", "image/gif"),
                _ => (Pdf, "書類.pdf", "application/pdf"),
            };
            var id = await NewRowAsync();
            var empty = await ReadAsync(id, column);
            Log("書く前 (空)", empty);
            Assert.That(await WriteAsync(id, (column, Change(name, contentType, content))), Is.True);
            var read = await ReadAsync(id, column);
            Log("書いた後", read);
            Assert.That(await WriteAsync(id, (column, JsonSerializer.Serialize(new { Deleted = true }))), Is.True);
            var deleted = await ReadAsync(id, column);
            Log("消した後", deleted);
            Assert.Multiple(() =>
            {
                Assert.That(empty, Is.Null, "空のフィールド");
                Assert.That(read?.Content, Is.EqualTo(content), "中身");
                Assert.That(read?.FileName, Is.EqualTo(name), "ファイル名");
                Assert.That(read?.ContentType, Is.EqualTo(expectedType), "種類");
                Assert.That(deleted, Is.Null, "消した後");
            });
        }

        [TestCase("日本語 ファイル (1).txt")]
        [TestCase("a b+c%20&#=;,!.txt")]
        [TestCase("O'Neil.txt")]
        [TestCase("100%.txt")]
        [TestCase("x%y.txt")]
        [TestCase("%E3%83%A1.txt")]
        public async Task 日本語と空白と記号のファイル名(string name)
        {
            var id = await NewRowAsync();
            foreach (var column in Columns)
            {
                Assert.That(await WriteAsync(id, (column, Change(name, "text/plain", Text))), Is.True);
                var read = await ReadAsync(id, column);
                Log($"{column} {name}", read);
                Assert.Multiple(() =>
                {
                    Assert.That(read?.Content, Is.EqualTo(Text), column);
                    Assert.That(read?.FileName, Is.EqualTo(name), column);
                });
            }
        }

        /// <summary>種類を application/octet-stream と指定したテキストは、名前が .txt なら text/plain、ほかは指定のまま保存される (モックも同じ)。</summary>
        [TestCase("メモ.txt", "text/plain")]
        [TestCase("メモ.bin", "application/octet-stream")]
        public async Task 種類をoctet_streamと指定したテキストの保存の種類(string name, string expectedType)
        {
            var id = await NewRowAsync();
            Assert.That(await WriteAsync(id, ("埋め込み", Change(name, "application/octet-stream", Text))), Is.True);
            var read = await ReadAsync(id, "埋め込み");
            Log($"octet-stream {name}", read);
            Assert.Multiple(() =>
            {
                Assert.That(read?.Content, Is.EqualTo(Text));
                Assert.That(read?.FileName, Is.EqualTo(name));
                Assert.That(read?.ContentType, Is.EqualTo(expectedType));
            });
        }

        /// <summary>
        /// 既知の制限 (FileMaker の仕様): ファイル名の "・\ は _ に置き換わって保存される (%22 などで送っても同じ)。生の / はパスの区切りになり、
        /// 最後の / より後ろだけが名前になる (%2F なら - になる)。コネクターは "・\・/ を符号化せずにそのまま送る。
        /// ' は生で送ると 400 / 8310 になる (コネクターは %27 にして送るので ' のまま保存される = 上の往復)。実物の事実は生の要求で、コネクターの動きは更新で確かめる。
        /// </summary>
        [Test]
        public async Task 既知の制限_ファイル名の二重引用符と円記号は下線になりスラッシュは前が落ちる()
        {
            var id = await NewRowAsync();
            string Body(string name) => JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["埋め込み"] = Convert.ToBase64String(Text),
                ["埋め込み@com.filemaker.odata.Filename"] = name,
                ["埋め込み@com.filemaker.odata.ContentType"] = "text/plain",
            });
            var path = "Attachments(" + Uri.EscapeDataString(LiveSchema.Text(id)) + ")";

            //実物: 生の ' は 400 / 8310
            var apostrophe = await _live.SendAsync(HttpMethod.Patch, path, Body("O'Neil.txt"), edit: e => e.Headers.TryAddWithoutValidation("If-Match", "*"));
            //実物: %2F は -
            var slash = await _live.SendAsync(HttpMethod.Patch, path, Body("a%2Fb.txt"), edit: e => e.Headers.TryAddWithoutValidation("If-Match", "*"));
            var encodedSlash = await ReadAsync(id, "埋め込み");
            Log("実物 a%2Fb.txt", encodedSlash);

            //コネクター: そのまま送り、実物が置き換えて保存する
            var stored = new List<(string Name, string? Stored)>();
            foreach (var name in new[] { "a\"b\".txt", "a/b.txt", "d/e/f.txt", "a\\b.txt" })
            {
                Assert.That(await WriteAsync(id, ("埋め込み", Change(name, "text/plain", Text))), Is.True, name);
                var read = await ReadAsync(id, "埋め込み");
                Log($"コネクター {name}", read);
                stored.Add((name, read?.FileName));
            }
            Assert.Multiple(() =>
            {
                Assert.That(apostrophe.Status, Is.EqualTo(400), "実物: 生の ' の名前");
                Assert.That(apostrophe.Code, Is.EqualTo("8310"), "実物: 生の ' の名前");
                Assert.That((slash.Status, encodedSlash?.FileName), Is.EqualTo((200, "a-b.txt")), "実物: %2F は -");
                Assert.That(stored, Is.EqualTo(new[] { ("a\"b\".txt", (string?)"a_b_.txt"), ("a/b.txt", "b.txt"), ("d/e/f.txt", "f.txt"), ("a\\b.txt", "a_b.txt") }));
            });
        }

        [Test]
        public async Task 三つの列を同じ要求で書いて作成でも書く()
        {
            var id = await NewRowAsync();
            _live.Recorder.Clear();
            Assert.That(await WriteAsync(id, ("埋め込み", Change("a.gif", null, Gif)), ("外部保存", Change("b.pdf", null, Pdf)), ("外部保存セキュア", Change("c.txt", "text/plain", Text))), Is.True);
            Assert.That(_live.Recorder.Entries.Count(e => e.StartsWith("PATCH")), Is.EqualTo(1));
            var reads = new[] { await ReadAsync(id, "埋め込み"), await ReadAsync(id, "外部保存"), await ReadAsync(id, "外部保存セキュア") };

            var created = $"CLBA{_live.Run}-new";
            var insert = await _live.Connector.InsertAsync(new ConnectorInsertCommand
            {
                TableName = "Attachments",
                KeyColumnNames = new() { "AttachmentID" },
                Values = new()
                {
                    new() { ColumnName = "AttachmentID", Value = created },
                    new() { ColumnName = "外部保存", Value = Change("作成.gif", "image/gif", Gif) },
                    new() { ColumnName = "外部保存セキュア", Value = Change("作成.txt", null, Text) },
                },
            });
            _live.Track("Attachments", LiveSchema.Text(created));
            var createdReads = new[] { await ReadAsync(created, "外部保存"), await ReadAsync(created, "外部保存セキュア"), await ReadAsync(created, "埋め込み") };
            _live.DumpRequests("三つの列");
            Assert.Multiple(() =>
            {
                Assert.That(reads.Select(e => e?.Content), Is.EqualTo(new[] { Gif, Pdf, Text }));
                Assert.That(reads.Select(e => e?.FileName), Is.EqualTo(new[] { "a.gif", "b.pdf", "c.txt" }));
                Assert.That(insert.KeyValues.Single(), Is.EqualTo(created));
                Assert.That(createdReads[0]?.Content, Is.EqualTo(Gif));
                Assert.That(createdReads[1]?.Content, Is.EqualTo(Text));
                Assert.That(createdReads[2], Is.Null);
            });
        }

        [TestCase("埋め込み", 1)]
        [TestCase("外部保存", 1)]
        [TestCase("外部保存セキュア", 1)]
        [TestCase("埋め込み", 5)]
        [TestCase("外部保存セキュア", 5)]
        [TestCase("埋め込み", 20)]
        [TestCase("外部保存", 20)]
        public async Task 大きいファイル(string column, int megabytes)
        {
            var content = new byte[megabytes * 1024 * 1024];
            new Random(megabytes).NextBytes(content);
            var id = await NewRowAsync();
            var watch = Stopwatch.StartNew();
            try
            {
                var written = await WriteAsync(id, (column, Change($"large-{megabytes}MB.bin", null, content)));
                LiveEnv.Log($"{megabytes} MB の書き込み: IsUpdated={written} ({watch.Elapsed.TotalSeconds:F1} 秒)");
            }
            catch (FileMakerException e)
            {
                LiveEnv.Log($"{megabytes} MB の書き込み: 例外 {e.Kind} HTTP {(int?)e.StatusCode} FileMaker {e.ErrorCode} / {e.Message} ({watch.Elapsed.TotalSeconds:F1} 秒)");
                _live.DumpRequests("大きいファイル");
                throw;
            }
            watch.Restart();
            var read = await ReadAsync(id, column);
            LiveEnv.Log($"{megabytes} MB の読み出し: {read?.Content.Length} バイト ({watch.Elapsed.TotalSeconds:F1} 秒)");
            Assert.That(read?.Content.SequenceEqual(content), Is.True);
        }
    }
}
