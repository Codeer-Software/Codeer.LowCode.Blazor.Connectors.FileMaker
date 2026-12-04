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
using Codeer.LowCode.Blazor.SystemSettings;
using System.Data.Common;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// サンプルアプリ (Source/Example) の画面がサーバーで通る経路を、画面を出さずにサーバー側の入口から実物の FileMaker Server で通す。
    /// 保存 = 本体の <see cref="ModuleDataIO.SubmitWithTransactionAsync"/>、ダウンロード = <see cref="FileMakerContainers.GetContainerAsync"/>
    /// (サンプルの FileMakerContainersController が呼ぶもの)。モジュールはサンプルの Product と同じ形 (オブジェクトフィールドのフィールド Catalog・列 カタログ) と、
    /// 表 Attachments の 3 つの保存方法 (埋め込み / 外部保存 / 外部保存セキュア) を 3 フィールドで持つモジュール。
    /// 画面の部品はモック相手と同じコードなので、実物で違いが出うるのはここだけ。実行ごとに一意なキーの行を作り、終わりに消す。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveContainerModuleTest
    {
        static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[]/Count 0>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");
        static readonly byte[] Gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        static readonly byte[] Text = Encoding.UTF8.GetBytes("CLB FileMaker 添付 テキスト\r\n2 行目");

        LiveSchema _live = null!;
        DbAccessor _accessor = null!;
        ModuleDataIO _io = null!;
        int _serial;

        static void AddModules(DesignData d)
        {
            //サンプルの Product と同じ: オブジェクトフィールドのフィールド (列 カタログ)
            d.Modules.Find("Product")!.Fields.Add(new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = "カタログ", MaxFileSizeMB = 10 });

            var attachment = new ModuleDesign { Name = "Attachment", DataSourceName = TestConnections.DataSourceName, DbTable = "Attachments", CanCreate = true, CanUpdate = true, CanDelete = true };
            attachment.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "AttachmentID", IsManualInput = true });
            attachment.Fields.Add(new TextFieldDesign { Name = "Title", DbColumn = "Title" });
            attachment.Fields.Add(new FileMakerContainerFieldDesign { Name = "Embedded", DbColumn = "埋め込み" });
            attachment.Fields.Add(new FileMakerContainerFieldDesign { Name = "External", DbColumn = "外部保存" });
            attachment.Fields.Add(new FileMakerContainerFieldDesign { Name = "Secure", DbColumn = "外部保存セキュア" });
            ((IEditableModuleDesign)d.Modules).Add(attachment);
        }

        [OneTimeSetUp]
        public void Start()
        {
            _live = LiveSchema.Start(s => s.TimeoutSeconds = 300, AddModules);
            //ダウンロードの入口には io に渡したアクセサが要る (サンプルの DataService.DbAccess と同じ形)
            _accessor = new DbAccessor(TestConnections.DataSources) { Connectors = new[] { _live.Connector } };
            _io = new ModuleDataIO(_live.Design, new LiveAuth(), _accessor, null!);
        }

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_accessor != null) await _accessor.DisposeAsync();
            if (_live != null) await _live.DisposeAsync();
        }

        string NewKey(string prefix) => $"{prefix}{_live.Run}-{Interlocked.Increment(ref _serial)}";

        static string Change(string name, string? contentType, byte[] content)
        {
            var change = new Dictionary<string, string> { ["Name"] = name, ["Base64"] = Convert.ToBase64String(content) };
            if (contentType != null) change["ContentType"] = contentType;
            return JsonSerializer.Serialize(change);
        }

        const string Deleted = "{\"Deleted\":true}";

        async Task<string?> SubmitAsync(string module, string id, bool add, Action<ModuleData> fill)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            fill(data);
            var submit = new ModuleSubmitData { ModuleName = module, Id = id };
            if (add) submit.Add = new() { data };
            else submit.Update = new() { data };
            var result = (await _io.SubmitWithTransactionAsync(new() { submit })).Single();
            if (!string.IsNullOrEmpty(result.ExceptionMessage)) _live.DumpRequests($"保存の失敗 ({module} {id})");
            return result.ExceptionMessage;
        }

        Task<FileMakerContainerFile?> DownloadAsync(string module, string id, string field, ModuleDataIO? io = null, DesignData? design = null)
            => FileMakerContainers.GetContainerAsync(_accessor, io ?? _io, design ?? _live.Design, module, id, field);

        //保存された種類 (ダウンロードの入口は種類を返さないので、接続で $value の Content-Type を読む)
        async Task<string?> StoredTypeAsync(string table, string id, string column)
            => (await _live.Connection.ReadContainerAsync(table, LiveSchema.Text(id), column))?.ContentType;

        static void Log(string title, FileMakerContainerFile? file)
            => LiveEnv.Log(file == null ? $"{title}: ファイルなし (null)" : $"{title}: {file.Content.Length} バイト・名前 {file.FileName}");

        async Task<string?> ProductNameAsync(string code)
        {
            var result = await _live.SendAsync(HttpMethod.Get, $"Products({Uri.EscapeDataString(LiveSchema.Text(code))})?$select=ProductName");
            Assert.That(result.Status, Is.EqualTo(200), result.ToString());
            using var document = JsonDocument.Parse(result.Body);
            return document.RootElement.GetProperty("ProductName").GetString();
        }

        // ---------------------------------------------------------------- サンプルの Product と同じ形のモジュール

        [Test]
        public async Task 本体の保存で作成と同時に付けて差し替えてほかの項目だけ更新して消す()
        {
            var code = NewKey("CLBM");
            _live.Track("Products", LiveSchema.Text(code));
            _live.Recorder.Clear();

            //作成と同時にファイルを付ける (日本語のファイル名)
            var created = await SubmitAsync("Product", code, true, d =>
            {
                d.Fields["ProductName"] = new TextFieldData { Value = "添付の確認" };
                d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = Change("カタログ 2026年版.pdf", "application/pdf", Pdf) };
            });
            var posts = _live.Recorder.Entries.Count(e => e.StartsWith("POST"));
            var afterCreate = await DownloadAsync("Product", code, "Catalog");
            Log("作成の後", afterCreate);
            var typeAfterCreate = await StoredTypeAsync("Products", code, "カタログ");

            //既存の行のファイルを差し替える (種類なしのテキスト)
            var replaced = await SubmitAsync("Product", code, false, d => d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = Change("仕様メモ.txt", null, Text) });
            var afterReplace = await DownloadAsync("Product", code, "Catalog");
            Log("差し替えの後", afterReplace);
            var typeAfterReplace = await StoredTypeAsync("Products", code, "カタログ");

            //ファイルを触らずほかの項目だけ更新 (画面は保存の後の値 {"HasFile":true,...} のまま送る・フィールドを送らない、の両方)
            _live.Recorder.Clear();
            var renamed = await SubmitAsync("Product", code, false, d =>
            {
                d.Fields["ProductName"] = new TextFieldData { Value = "添付の確認 (名前だけ変更)" };
                d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = "{\"HasFile\":true,\"Name\":\"仕様メモ.txt\"}" };
            });
            var renamedPatch = _live.Recorder.Entries.Single(e => e.StartsWith("PATCH"));
            var renamedOnly = await SubmitAsync("Product", code, false, d => d.Fields["ProductName"] = new TextFieldData { Value = "添付の確認 (名前だけ変更 2)" });
            var afterRename = await DownloadAsync("Product", code, "Catalog");
            Log("ほかの項目だけ更新した後", afterRename);
            var name = await ProductNameAsync(code);

            //消す
            var deleted = await SubmitAsync("Product", code, false, d => d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = Deleted });
            var afterDelete = await DownloadAsync("Product", code, "Catalog");
            Log("消した後", afterDelete);
            var rawAfterDelete = await _live.Connection.ReadContainerAsync("Products", LiveSchema.Text(code), "カタログ");
            _live.DumpRequests("本体の保存とダウンロード");

            Assert.Multiple(() =>
            {
                Assert.That(created, Is.Null.Or.Empty, "作成");
                Assert.That(posts, Is.EqualTo(1), "作成は 1 要求 (ファイルも同じ POST)");
                Assert.That(afterCreate?.Content, Is.EqualTo(Pdf), "作成の後の中身");
                Assert.That(afterCreate?.FileName, Is.EqualTo("カタログ 2026年版.pdf"), "作成の後の名前");
                Assert.That(typeAfterCreate, Is.EqualTo("application/pdf"), "作成の後の種類");

                Assert.That(replaced, Is.Null.Or.Empty, "差し替え");
                Assert.That(afterReplace?.Content, Is.EqualTo(Text), "差し替えの後の中身");
                Assert.That(afterReplace?.FileName, Is.EqualTo("仕様メモ.txt"), "差し替えの後の名前");
                Assert.That(typeAfterReplace, Is.EqualTo("text/plain"), "差し替えの後の種類 (種類なしの .txt)");

                Assert.That(renamed, Is.Null.Or.Empty, "ほかの項目だけの更新");
                Assert.That(renamedPatch, Does.Not.Contain("カタログ"), "ほかの項目だけの更新は オブジェクトフィールドを送らない");
                Assert.That(renamedOnly, Is.Null.Or.Empty, "フィールドを送らない更新");
                Assert.That(name, Is.EqualTo("添付の確認 (名前だけ変更 2)"));
                Assert.That(afterRename?.Content, Is.EqualTo(Text), "ほかの項目だけ更新してもファイルが残る");
                Assert.That(afterRename?.FileName, Is.EqualTo("仕様メモ.txt"));

                Assert.That(deleted, Is.Null.Or.Empty, "消す");
                Assert.That(afterDelete, Is.Null, "消した後のダウンロード");
                Assert.That(rawAfterDelete, Is.Null, "消した後の $value");
            });
        }

        [Test]
        public async Task 本体の保存で1MBのファイルを付けてダウンロードできる()
        {
            var content = new byte[1024 * 1024];
            new Random(1).NextBytes(content);
            var code = NewKey("CLBM");
            _live.Track("Products", LiveSchema.Text(code));
            var created = await SubmitAsync("Product", code, true, d =>
            {
                d.Fields["ProductName"] = new TextFieldData { Value = "1MB の添付" };
                d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = Change("大きい資料 (1MB).bin", null, content) };
            });
            var file = await DownloadAsync("Product", code, "Catalog");
            Log("1MB", file);
            var type = await StoredTypeAsync("Products", code, "カタログ");
            LiveEnv.Log("種類: " + type);
            _live.Recorder.Clear();
            Assert.Multiple(() =>
            {
                Assert.That(created, Is.Null.Or.Empty);
                Assert.That(file?.Content.SequenceEqual(content), Is.True, "中身");
                Assert.That(file?.FileName, Is.EqualTo("大きい資料 (1MB).bin"));
                Assert.That(type, Is.EqualTo("application/octet-stream"));
            });
        }

        [Test]
        public async Task ダウンロードはファイルの無い行と無い行で見つからない()
        {
            var code = NewKey("CLBM");
            _live.Track("Products", LiveSchema.Text(code));
            Assert.That(await SubmitAsync("Product", code, true, d => d.Fields["ProductName"] = new TextFieldData { Value = "ファイルなし" }), Is.Null.Or.Empty);
            _live.Recorder.Clear();

            var noFile = await DownloadAsync("Product", code, "Catalog");
            var noFileRequests = _live.Recorder.Entries;
            _live.DumpRequests("ファイルの無い行");
            var noRow = await DownloadAsync("Product", code + "-none", "Catalog");
            var noRowRequests = _live.Recorder.Entries;
            _live.DumpRequests("無い行");
            Assert.Multiple(() =>
            {
                Assert.That(noFile, Is.Null, "ファイルの無い行");
                Assert.That(noFileRequests.Count(e => e.Contains("/$value")), Is.EqualTo(1), "ファイルの無い行は $value を読んで空と分かる");
                Assert.That(noRow, Is.Null, "無い行");
                Assert.That(noRowRequests.Any(e => e.Contains("/$value")), Is.False, "無い行は中身を読みに行かない");
            });
        }

        //モック相手の ContainerTest.フィールドの権限で読めないフィールドのダウンロードは見つからない と同じ権限の設定
        [TestCase(false, Description = "行の ProductName が読み取りの条件に合わない")]
        [TestCase(true, Description = "条件に合えば読める (対照)")]
        public async Task 読み取りの権限の無い利用者のダウンロードは見つからない(bool readable)
        {
            var code = NewKey("CLBM");
            _live.Track("Products", LiveSchema.Text(code));
            Assert.That(await SubmitAsync("Product", code, true, d =>
            {
                d.Fields["ProductName"] = new TextFieldData { Value = "権限の確認" };
                d.Fields["Catalog"] = new FileMakerContainerFieldData { Value = Change("権限.txt", "text/plain", Text) };
            }), Is.Null.Or.Empty);

            var design = MockHarness.CreateDesign();
            AddModules(design);
            var permission = new PermissionFieldDesign { Name = "CatalogPermission", TargetFields = new() { "Catalog" } };
            permission.ReadCondition.ModuleName = "Product";
            permission.ReadCondition.Condition = MultiMatchCondition.And(Match("ProductName.Value", MatchComparison.Equal, MultiTypeValue.Create(readable ? "権限の確認" : "別の名前")));
            design.Modules.Find("Product")!.Fields.Add(permission);
            LiveEnv.AdjustDesign(design);
            var io = new ModuleDataIO(design, new LiveAuth(), _accessor, null!);

            _live.Recorder.Clear();
            var file = await DownloadAsync("Product", code, "Catalog", io, design);
            var requests = _live.Recorder.Entries;
            _live.DumpRequests(readable ? "読める利用者" : "読めない利用者");
            Assert.Multiple(() =>
            {
                Assert.That(file != null, Is.EqualTo(readable));
                Assert.That(requests.Any(e => e.Contains("/$value")), Is.EqualTo(readable), "読めなければ中身を読みに行かない");
                if (readable) Assert.That(file?.Content, Is.EqualTo(Text));
            });
        }

        // ---------------------------------------------------------------- 3 つの保存方法を 1 つのモジュールに

        [Test]
        public async Task 三つの保存方法のフィールドを持つモジュールで作成と差し替えと消すとほかの項目の更新()
        {
            var id = NewKey("CLBMA");
            _live.Track("Attachments", LiveSchema.Text(id));
            _live.Recorder.Clear();
            var created = await SubmitAsync("Attachment", id, true, d =>
            {
                d.Fields["Title"] = new TextFieldData { Value = "3 つの保存方法" };
                d.Fields["Embedded"] = new FileMakerContainerFieldData { Value = Change("埋め込み.gif", null, Gif) };
                d.Fields["External"] = new FileMakerContainerFieldData { Value = Change("外部 保存.pdf", "application/pdf", Pdf) };
                d.Fields["Secure"] = new FileMakerContainerFieldData { Value = Change("セキュア.txt", null, Text) };
            });
            var createRequests = _live.Recorder.Entries.Count(e => e.StartsWith("POST") || e.StartsWith("PATCH"));
            async Task<FileMakerContainerFile?[]> ReadAllAsync(string title)
            {
                var files = new[] { await DownloadAsync("Attachment", id, "Embedded"), await DownloadAsync("Attachment", id, "External"), await DownloadAsync("Attachment", id, "Secure") };
                for (var i = 0; i < files.Length; i++) Log($"{title} {new[] { "埋め込み", "外部保存", "外部保存セキュア" }[i]}", files[i]);
                return files;
            }
            var afterCreate = await ReadAllAsync("作成の後");
            var types = new[] { await StoredTypeAsync("Attachments", id, "埋め込み"), await StoredTypeAsync("Attachments", id, "外部保存"), await StoredTypeAsync("Attachments", id, "外部保存セキュア") };

            //1 つを差し替え、1 つを消し、1 つは触らない (同じ保存)
            _live.Recorder.Clear();
            var changed = await SubmitAsync("Attachment", id, false, d =>
            {
                d.Fields["Embedded"] = new FileMakerContainerFieldData { Value = Change("差し替え.txt", "text/plain", Text) };
                d.Fields["External"] = new FileMakerContainerFieldData { Value = Deleted };
                d.Fields["Secure"] = new FileMakerContainerFieldData { Value = "{\"HasFile\":true,\"Name\":\"セキュア.txt\"}" };
            });
            var changeRequests = _live.Recorder.Entries.Count(e => e.StartsWith("PATCH"));
            var afterChange = await ReadAllAsync("差し替えと消した後");

            //ほかの項目だけ
            var titled = await SubmitAsync("Attachment", id, false, d => d.Fields["Title"] = new TextFieldData { Value = "題名だけ変更" });
            var afterTitle = await ReadAllAsync("題名だけ更新した後");
            _live.DumpRequests("3 つの保存方法");

            Assert.Multiple(() =>
            {
                Assert.That(created, Is.Null.Or.Empty, "作成");
                Assert.That(createRequests, Is.EqualTo(1), "作成は 1 要求");
                Assert.That(afterCreate.Select(e => e?.Content), Is.EqualTo(new[] { Gif, Pdf, Text }), "作成の後の中身");
                Assert.That(afterCreate.Select(e => e?.FileName), Is.EqualTo(new[] { "埋め込み.gif", "外部 保存.pdf", "セキュア.txt" }), "作成の後の名前");
                Assert.That(types, Is.EqualTo(new[] { "image/gif", "application/pdf", "text/plain" }), "作成の後の種類");

                Assert.That(changed, Is.Null.Or.Empty, "差し替えと消す");
                Assert.That(changeRequests, Is.EqualTo(1), "差し替えと消すは 1 要求");
                Assert.That(afterChange[0]?.Content, Is.EqualTo(Text), "埋め込みの差し替え");
                Assert.That(afterChange[0]?.FileName, Is.EqualTo("差し替え.txt"));
                Assert.That(afterChange[1], Is.Null, "外部保存を消した");
                Assert.That(afterChange[2]?.Content, Is.EqualTo(Text), "外部保存セキュアは残る");
                Assert.That(afterChange[2]?.FileName, Is.EqualTo("セキュア.txt"));

                Assert.That(titled, Is.Null.Or.Empty, "題名だけの更新");
                Assert.That(afterTitle.Select(e => e?.FileName), Is.EqualTo(new[] { "差し替え.txt", null, "セキュア.txt" }), "題名だけ更新してもファイルは変わらない");
            });
        }

        // ---------------------------------------------------------------- $value の Accept (事実の記録)

        static string Hex(byte[] bytes) => string.Join(" ", bytes.Select(e => e.ToString("X2")));

        /// <summary>
        /// $value を Accept ごとに生の要求で読み、返るバイトを 16 進で記録する (コネクターは */* で読む)。
        /// 実物 26.0.3: text/plain は保存された種類によらず中身でなくファイル名 (UTF-8 のバイト) を返す (20 バイトの probe.txt が 9 バイトになるのは名前 "probe.txt")。
        /// application/octet-stream は画像・PDF では名前、テキストと octet-stream の保存では中身。*/*・application/json・保存された種類そのものは中身。
        /// </summary>
        [Test]
        public async Task 事実の記録_値の読み出しのAcceptごとの応答()
        {
            var id = NewKey("CLBMA");
            await _live.SeedAsync("Attachments", LiveSchema.Text(id), new Dictionary<string, object?> { ["AttachmentID"] = id, ["Title"] = "Accept の確認" });
            var cases = new (string Name, string? Type, byte[] Content)[]
            {
                ("probe.txt", null, Encoding.UTF8.GetBytes("CLB FileMaker 添付")),
                ("x.txt", "text/plain", Text),
                ("pixel.gif", null, Gif),
                ("書類.pdf", null, Pdf),
                ("data.bin", null, new byte[] { 0x00, 0x01, 0x02, 0xFE, 0xFF, 0x41, 0x42, 0x43 }),
            };
            var accepts = new[] { "text/plain", "application/octet-stream", "*/*", "application/json" };

            var results = new List<(string Name, string Stored, string Accept, int Status, string? Type, byte[] Body, byte[] Content)>();
            foreach (var c in cases)
            {
                var updated = await _live.Connector.UpdateAsync(new ConnectorUpdateCommand
                {
                    TableName = "Attachments",
                    Key = new() { new() { ColumnName = "AttachmentID", Value = id } },
                    Values = new() { new() { ColumnName = "埋め込み", Value = Change(c.Name, c.Type, c.Content) } },
                });
                Assert.That(updated.IsUpdated, Is.True, c.Name);
                var stored = await StoredTypeAsync("Attachments", id, "埋め込み") ?? "?";
                LiveEnv.Log($"---- {c.Name}: 書いた中身 {c.Content.Length} バイト・保存された種類 {stored}・名前 {Encoding.UTF8.GetByteCount(c.Name)} バイト");
                LiveEnv.Log($"  書いた中身: {Hex(c.Content)}");
                LiveEnv.Log($"  名前の UTF-8: {Hex(Encoding.UTF8.GetBytes(c.Name))}");
                foreach (var accept in accepts.Concat(accepts.Contains(stored) ? Array.Empty<string>() : new[] { stored }))
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"Attachments({Uri.EscapeDataString(LiveSchema.Text(id))})/{Uri.EscapeDataString("埋め込み")}/$value");
                    request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
                    using var response = await _live.Raw.SendAsync(request);
                    var body = await response.Content.ReadAsByteArrayAsync();
                    var type = response.Content.Headers.ContentType?.MediaType;
                    results.Add((c.Name, stored, accept, (int)response.StatusCode, type, body, c.Content));
                    LiveEnv.Log($"  Accept: {accept} → HTTP {(int)response.StatusCode}・Content-Type {response.Content.Headers.ContentType}・{body.Length} バイト"
                        + (body.SequenceEqual(c.Content) ? " = 中身" : body.SequenceEqual(Encoding.UTF8.GetBytes(c.Name)) ? " = ファイル名" : ""));
                    LiveEnv.Log($"    16 進: {Hex(body)}");
                }
            }

            Assert.Multiple(() =>
            {
                foreach (var r in results)
                {
                    var title = $"{r.Name} (保存 {r.Stored}) Accept {r.Accept}";
                    var name = Encoding.UTF8.GetBytes(r.Name);
                    //text/plain は保存された種類によらず (テキストのファイルでも)、中身でなくファイル名 (UTF-8) を text/plain で返す
                    if (r.Accept == "text/plain") Assert.That((r.Status, r.Type, r.Body), Is.EqualTo((200, "text/plain", name)), title);
                    //application/octet-stream は、画像・PDF ではファイル名 (text/plain)、テキストと octet-stream の保存では中身 (種類は octet-stream)
                    else if (r.Accept == "application/octet-stream")
                        Assert.That((r.Status, r.Type, r.Body), Is.EqualTo(r.Stored is "image/gif" or "application/pdf" ? (200, "text/plain", name) : (200, "application/octet-stream", r.Content)), title);
                    //*/* (コネクター)・application/json・保存された種類そのものは中身を保存された種類で返す
                    else Assert.That((r.Status, r.Type, r.Body), Is.EqualTo((200, r.Stored, r.Content)), title);
                }
            });
        }

        // ---------------------------------------------------------------- ログインの経路の前提

        /// <summary>
        /// サンプルの AccountController.LoginFileMaker は FromDataSources の接続で VerifyAccountAsync を呼ぶ。接続文字列に CertificateThumbprint が無いと OS の証明書の検証だけなので、
        /// 実物の既定の自己署名の証明書では TLS でつながらず、アカウントの誤りでない失敗 (Failed) になる (証明書の検証で止まるので、資格情報は送られない)。
        /// CertificateThumbprint を書いたときにつながることは LiveCertificateTest で確かめている。
        /// </summary>
        [Test]
        public async Task 事実の記録_FromDataSourcesの接続は拇印なしでは自己署名の証明書の実物につながらない()
        {
            var password = LiveEnv.Env("CLB_FILEMAKER_TEST_SALES_PASSWORD");
            if (password == null) Assert.Ignore("CLB_FILEMAKER_TEST_SALES_PASSWORD がない");
            var builder = new DbConnectionStringBuilder
            {
                ["Provider"] = "FileMaker",
                ["Host"] = LiveEnv.Host,
                ["Database"] = LiveEnv.Database,
                ["User"] = LiveEnv.User,
                ["Password"] = _live.Password,
            };
            var connection = FileMakerConnection.FromDataSources(new[] { new DataSource { Name = "FileMakerLoginProbe", DataSourceType = DataSourceType.Connector, ConnectionString = builder.ConnectionString } }).Single();
            var result = await connection.VerifyAccountAsync("taro.yamada@example.com", password!, "CLBIdentity");
            LiveEnv.Log($"FromDataSources の接続 (拇印なし): {result.Status} / {result.Message}");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
        }
    }
}
