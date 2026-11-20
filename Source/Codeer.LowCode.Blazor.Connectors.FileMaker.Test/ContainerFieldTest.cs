using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text.Json.Nodes;
using JsonObject = System.Text.Json.Nodes.JsonObject;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>オブジェクトフィールドのフィールド (クライアント用パッケージ) のうち、モジュールを作らずに確かめられるところ (モジュールに載る前は保存済みのレコードとして動く)。</summary>
    public class ContainerFieldTest
    {
        static async Task<FileMakerContainerField> CreateAsync(string? value = "{}", int maxFileSizeMB = 10, bool required = false)
        {
            var field = new FileMakerContainerField(new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = "カタログ", MaxFileSizeMB = maxFileSizeMB, IsRequired = required });
            await field.InitializeDataAsync(new FileMakerContainerFieldData { Value = value });
            return field;
        }

        static JsonObject? Submitted(FileMakerContainerField field)
            => field.GetSubmitData().FieldData is FileMakerContainerFieldData data ? JsonNode.Parse(data.Value!)!.AsObject() : null;

        [Test]
        public void サーバーが名前で見る型の名前と一致する()
            => Assert.That(typeof(FileMakerContainerFieldDesign).FullName, Is.EqualTo(FileMakerDbAccessor.ContainerFieldDesignTypeFullName));

        [Test]
        public void デザインとデータはJSONで型ごと往復する()
        {
            FileMakerFieldsInitializer.Initialize();
            var design = new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = "カタログ", MaxFileSizeMB = 3 };
            var restored = (FileMakerContainerFieldDesign)JsonConverterEx.DeserializeObject<FieldDesignBase>(JsonConverterEx.SerializeObject(design, typeof(FieldDesignBase)))!;
            Assert.That((restored.DbColumn, restored.MaxFileSizeMB), Is.EqualTo(("カタログ", 3)));

            var data = new FileMakerContainerFieldData { Value = "{}" };
            var restoredData = (FileMakerContainerFieldData)JsonConverterEx.DeserializeObject<FieldDataBase>(JsonConverterEx.SerializeObject(data, typeof(FieldDataBase)))!;
            Assert.That(restoredData.Value, Is.EqualTo("{}"));
        }

        [Test]
        public void 既定の上限は10MBで検索の部品を持たずコピーでは写さない()
        {
            var design = new FileMakerContainerFieldDesign();
            Assert.That(design.MaxFileSizeMB, Is.EqualTo(10));
            Assert.That(design.GetSearchWebComponentTypeFullName(), Is.Empty);
            Assert.That(design.GetSearchControlTypeFullName(), Is.Empty);
            Assert.That(((IConfirmCopyFieldDesign)design).NeedCopy, Is.False);
        }

        [Test]
        public async Task 読んだ値は変更なしでファイルの有無は分からない()
        {
            var field = await CreateAsync();
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
            Assert.That((field.HasSavedFile, field.SavedFileName, field.Pending, field.IsDeleted, field.CanDelete), Is.EqualTo(((bool?)null, (string?)null, (FileMakerContainerField.PendingFile?)null, false, true)));
        }

        [Test]
        public async Task 読み直さない保存の後の値はファイルの有無と名前が分かり送らない()
        {
            var field = await CreateAsync("{\"HasFile\":true,\"Name\":\"a.png\"}");
            Assert.That((field.HasSavedFile, field.SavedFileName, field.GetSubmitData().FieldData), Is.EqualTo(((bool?)true, "a.png", (FieldDataBase?)null)));
            var none = await CreateAsync("{\"HasFile\":false}");
            Assert.That((none.HasSavedFile, none.CanDelete), Is.EqualTo(((bool?)false, false)));
        }

        [Test]
        public async Task ファイルを選ぶと名前と種類とBase64を送り取り消すと送らない()
        {
            var field = await CreateAsync();
            Assert.That(await field.SetFileAsync("a.pdf", "application/pdf", new byte[] { 1, 2, 3 }), Is.True);
            Assert.That(field.IsModified, Is.True);
            Assert.That(Submitted(field)!.ToJsonString(), Is.EqualTo(new JsonObject { ["Name"] = "a.pdf", ["ContentType"] = "application/pdf", ["Base64"] = "AQID" }.ToJsonString()));
            Assert.That((field.Pending!.Name, field.Pending.Size, field.CanDelete), Is.EqualTo(("a.pdf", 3L, false)));

            await field.ClearPendingAsync();
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }

        [Test]
        public async Task 種類が分からなければ種類を送らない()
        {
            var field = await CreateAsync();
            await field.SetFileAsync("a.bin", string.Empty, new byte[] { 1 });
            Assert.That(Submitted(field)!.Select(e => e.Key), Is.EqualTo(new[] { "Name", "Base64" }));
        }

        [Test]
        public async Task 消す印を付けると削除を送り外すと送らない()
        {
            var field = await CreateAsync();
            await field.SetDeletedAsync(true);
            Assert.That(Submitted(field)!.ToJsonString(), Is.EqualTo("{\"Deleted\":true}"));
            await field.SetDeletedAsync(false);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }

        [Test]
        public async Task データありで初期化した後にデータなしで読み直すと空になり変更なし()
        {
            //ファイルのあるレコードを開き、消す印を付ける
            var field = await CreateAsync("{\"HasFile\":true,\"Name\":\"a.png\"}");
            await field.SetDeletedAsync(true);
            Assert.That(field.IsModified, Is.True);

            //読み直したレコードに列のキーが無い (値が null の列) と、本体は InitializeDataAsync(null) を呼ぶ
            await field.InitializeDataAsync(null);

            Assert.That((field.IsModified, field.IsDeleted, field.SavedFileName, field.GetSubmitData().FieldData),
                Is.EqualTo((false, false, (string?)null, (FieldDataBase?)null)));
        }

        [Test]
        public async Task ファイルが無いと分かっていれば消す印を付けられない()
        {
            var field = await CreateAsync("{\"HasFile\":false}");
            await field.SetDeletedAsync(true);
            Assert.That((field.IsDeleted, field.IsModified), Is.EqualTo((false, false)));
        }

        [Test]
        public async Task 消す印の後にファイルを選ぶと差し替えになる()
        {
            var field = await CreateAsync();
            await field.SetDeletedAsync(true);
            await field.SetFileAsync("b.txt", "text/plain", new byte[] { 65 });
            Assert.That((field.IsDeleted, Submitted(field)!["Name"]!.GetValue<string>()), Is.EqualTo((false, "b.txt")));
        }

        [Test]
        public async Task 上限を超えるファイルは入れずに入力エラー()
        {
            var field = await CreateAsync(maxFileSizeMB: 1);
            Assert.That(await field.SetFileAsync("big.bin", null, new byte[1024 * 1024 + 1]), Is.False);
            Assert.That((field.IsValid, field.Pending, field.IsModified), Is.EqualTo((false, (FileMakerContainerField.PendingFile?)null, false)));
        }

        [Test]
        public async Task 空のファイルは入れずに入力エラーで値は変わらない()
        {
            var field = await CreateAsync();
            Assert.That(await field.SetFileAsync("empty.txt", "text/plain", Array.Empty<byte>()), Is.False);
            Assert.That((field.IsValid, field.Pending, field.IsModified, field.GetSubmitData().FieldData),
                Is.EqualTo((false, (FileMakerContainerField.PendingFile?)null, false, (FieldDataBase?)null)));
            Assert.That(field.ErrorText, Does.Contain("empty.txt"));

            //選んであったファイルも、消す印も、空のファイルで置き換わらない
            await field.SetFileAsync("a.txt", "text/plain", new byte[] { 1 });
            var before = Submitted(field)!.ToJsonString();
            Assert.That(await field.SetFileAsync("empty.txt", null, Array.Empty<byte>()), Is.False);
            Assert.That((field.Pending!.Name, Submitted(field)!.ToJsonString()), Is.EqualTo(("a.txt", before)));
            await field.ClearPendingAsync();
            await field.SetDeletedAsync(true);
            Assert.That(await field.SetFileAsync("empty.txt", null, Array.Empty<byte>()), Is.False);
            Assert.That((field.IsDeleted, Submitted(field)!.ToJsonString()), Is.EqualTo((true, "{\"Deleted\":true}")));

            //ファイルを選び直せばエラーは消える
            Assert.That(await field.SetFileAsync("b.txt", "text/plain", new byte[] { 2 }), Is.True);
            Assert.That(field.IsValid, Is.True);
        }

        [TestCase("{}", false, true, Description = "有無が分からなければ通す")]
        [TestCase("{\"HasFile\":true,\"Name\":\"a\"}", false, true, Description = "ある")]
        [TestCase("{\"HasFile\":false}", false, false, Description = "無いと分かっている")]
        [TestCase("{}", true, false, Description = "消す印")]
        public async Task 必須はファイルが無いと分かっているときだけ止める(string value, bool delete, bool valid)
        {
            var field = await CreateAsync(value, required: true);
            if (delete) await field.SetDeletedAsync(true);
            Assert.That(await field.ValidateInput(), Is.EqualTo(valid));
            if (!valid)
            {
                await field.SetFileAsync("a.txt", "text/plain", new byte[] { 1 });
                Assert.That(await field.ValidateInput(), Is.True);
            }
        }

        [Test]
        public async Task スクリプトに値を出さない()
        {
            var field = await CreateAsync();
            var hidden = new[] { nameof(FileMakerContainerField.GetData), nameof(FileMakerContainerField.GetSubmitData), nameof(FileMakerContainerField.SetDataAsync) }
                .Select(e => typeof(FileMakerContainerField).GetMethod(e)!.GetCustomAttributes(typeof(Codeer.LowCode.Blazor.Script.ScriptHideAttribute), true).Length);
            Assert.That(hidden, Is.All.EqualTo(1));
            Assert.That(typeof(FileMakerContainerField).GetProperties().Select(e => e.Name), Does.Not.Contain("Value"));
            await Task.CompletedTask;
        }
    }
}
