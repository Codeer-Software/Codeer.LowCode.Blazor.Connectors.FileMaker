using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Data;
using System.Diagnostics;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、ほかの利用者が編集中 (ロック中) の行への書き込みを確かめる。
    /// スクリプト LockRecord (引数 = CustomerID。その行をレコードを開いた状態で 30 秒置き、復帰して "released" を返す) を別の接続で呼んでいる間に、コネクターから同じ行へ書く。
    /// 期待: 更新は 0 件 (IsUpdated = false = 競合の表示) にならず、ロック中と分かる例外 (FileMaker 301) になる。読み出しは通る。ロックが解けた後は同じ更新が通る。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveLockTest
    {
        [Test]
        public async Task ロック中の行への書き込みと読み出し()
        {
            await using var live = LiveSchema.Start();
            var id = $"CLBL{live.Run}";
            await live.SeedAsync("Customers", LiveSchema.Text(id), new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = "ロックの確認", ["Prefecture"] = "東京都", ["Status"] = "Active" });
            var key = new ConnectorColumnValue { ColumnName = "CustomerID", Value = id };
            ConnectorUpdateCommand Update(string prefecture, bool conditional) => new()
            {
                TableName = "Customers",
                Key = new() { key },
                Values = new() { new() { ColumnName = "Prefecture", Value = prefecture } },
                //条件つき = 版 (文字の列 Status を版の代わりに) と条件
                ExpectedVersion = conditional ? new() { ColumnName = "Status", Value = "Active" } : null,
                Where = conditional ? new ConnectorIsNullCondition { Column = new() { Name = "Contact Name" } } : null,
            };

            //ロックするスクリプトは別の接続 (別の HttpClient) で呼ぶ
            var locker = live.NewConnection();
            var watch = Stopwatch.StartNew();
            var lockTask = locker.RunScriptAsync("LockRecord", JsonSerializer.Serialize(id));
            await Task.Delay(TimeSpan.FromSeconds(4));
            Assert.That(lockTask.IsCompleted, Is.False, "スクリプトがすぐに終わった (ロックできていない)");

            async Task<(string Result, Exception? Error)> Try(string title, Func<Task<string>> action)
            {
                try
                {
                    var result = await action();
                    LiveEnv.Log($"{watch.Elapsed.TotalSeconds:F1} 秒 {title}: {result}");
                    return (result, null);
                }
                catch (Exception e)
                {
                    var fm = e as FileMakerException;
                    LiveEnv.Log($"{watch.Elapsed.TotalSeconds:F1} 秒 {title}: 例外 {e.GetType().Name} {fm?.Kind} HTTP {(int?)fm?.StatusCode} FileMaker {fm?.ErrorCode} / {e.Message}");
                    return ("例外", e);
                }
            }

            live.Recorder.Clear();
            var plain = await Try("条件なしの更新", async () => "IsUpdated=" + (await live.Connector.UpdateAsync(Update("大阪府", false))).IsUpdated);
            var conditional = await Try("条件つきの更新 (版・Where)", async () => "IsUpdated=" + (await live.Connector.UpdateAsync(Update("大阪府", true))).IsUpdated);
            var read = await Try("読み出し", async () =>
            {
                var rows = (await live.Connector.SelectAsync(new ConnectorSelectQuery
                {
                    Source = new() { TableName = "Customers", Where = new ConnectorCompareCondition { Column = new() { Name = "CustomerID" }, Comparison = ConnectorComparison.Equal, Value = id } },
                    Columns = new() { new() { Name = "CustomerID" }, new() { Name = "Prefecture" } },
                })).Rows;
                return string.Join(",", rows.Select(r => string.Join("|", r)));
            });
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Prefecture"] = new TextFieldData { Value = "福岡県" };
            var submit = await Try("本体の保存 (更新)", async () =>
                "ExceptionMessage=" + (await live.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = id, Update = new() { data } } })).Single().ExceptionMessage);
            var delete = await Try("削除", async () =>
            {
                await live.Connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "Customers", Key = new() { key } });
                return "例外なし";
            });
            var stillThere = await live.SendAsync(HttpMethod.Get, $"Customers({LiveSchema.Text(id)})?$select=CustomerID,Prefecture");
            live.DumpRequests("ロック中の要求と応答");
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(28)), "ロックの 30 秒の間に確かめ終わっていない");

            var released = await lockTask;
            LiveEnv.Log($"{watch.Elapsed.TotalSeconds:F1} 秒 LockRecord の結果: code {released.Code} / {released.ResultParameter}");
            var after = await Try("ロックが解けた後の更新", async () => "IsUpdated=" + (await live.Connector.UpdateAsync(Update("京都府", false))).IsUpdated);
            var afterConditional = await Try("ロックが解けた後の条件つきの更新", async () => "IsUpdated=" + (await live.Connector.UpdateAsync(Update("奈良県", true))).IsUpdated);
            live.DumpRequests("ロックが解けた後");

            static void LockError(string title, (string Result, Exception? Error) attempt)
            {
                var fm = attempt.Error as FileMakerException;
                Assert.That(fm, Is.Not.Null, $"{title}: ロック中と分かる例外にならなかった ({attempt.Result})");
                Assert.That(fm!.ErrorCode, Is.EqualTo("301"), title);
            }
            Assert.Multiple(() =>
            {
                LockError("条件なしの更新", plain);
                LockError("条件つきの更新", conditional);
                Assert.That(submit.Result, Does.Contain("301"), "本体の保存");
                LockError("削除", delete);
                Assert.That(read.Error, Is.Null, "読み出し");
                Assert.That(read.Result, Does.Contain("東京都"), "読み出し (ロック中は元の値)");
                Assert.That(stillThere.Status, Is.EqualTo(200), "ロック中の削除の後も行が残る");
                Assert.That((released.Code, released.ResultParameter), Is.EqualTo((0, "released")));
                Assert.That(after.Result, Is.EqualTo("IsUpdated=True"), "ロックが解けた後の更新");
                Assert.That(afterConditional.Result, Is.EqualTo("IsUpdated=True"), "ロックが解けた後の条件つきの更新");
            });
        }
    }
}
