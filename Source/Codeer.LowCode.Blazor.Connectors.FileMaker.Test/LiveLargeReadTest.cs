using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、10,000 行を超える表の読み出し (@odata.nextLink・MaxRows・$count・深い $skip・$apply) を確かめる。
    /// 表 CLBBulk (BulkID varchar(20) 主キー・Id varchar(20)・N 数字) を OData の DDL で作って 10,050 行入れ、終わりに表ごと消す (消せなければ行を消す)。
    /// 主キーを Id にしないのは、Id が FileMaker の OData では引用符なしで書けない名前 (400 / -1002) で、コネクターが主キーを並び・件数に使う読み出しが全部それで失敗するため。
    /// Id の列は別に持ち、コネクターで読めるかだけを 1 回確かめる。
    /// 時間がかかるので、ほかの実物のテストとは別に、最後に流す。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要・時間がかかる"), Category("Live"), NonParallelizable]
    public class LiveLargeReadTest
    {
        const string Table = "CLBBulk";
        const int RowCount = 10050;

        static string Id(int n) => "B" + n.ToString("D5", CultureInfo.InvariantCulture);

        [Test]
        public async Task 一万行を超える表の読み出し()
        {
            await using var live = LiveSchema.Start(s => s.TimeoutSeconds = 300);
            var created = await live.SendAsync(HttpMethod.Post, "FileMaker_Tables",
                "{\"tableName\":\"" + Table + "\",\"fields\":[{\"name\":\"BulkID\",\"type\":\"varchar(20)\",\"primary\":true},{\"name\":\"Id\",\"type\":\"varchar(20)\"},{\"name\":\"N\",\"type\":\"numeric\"}]}");
            Assert.That(created.Status, Is.EqualTo(201), "表を作れない (前の実行の表が残っている?)");
            var dropped = false;
            try
            {
                await InsertAsync(live);
                await ReadAsync(live);
            }
            finally
            {
                var drop = await live.SendAsync(HttpMethod.Delete, "FileMaker_Tables/" + Table);
                dropped = drop.Status == 204;
                if (!dropped)
                {
                    LiveEnv.Log("表を消せないので行を消す");
                    var rows = await live.SendAsync(HttpMethod.Delete, Table + "?$filter=" + Uri.EscapeDataString("N ge 0"));
                    LiveEnv.Log("行の削除: " + rows);
                }
                var after = await live.SendAsync(HttpMethod.Get, Table + "?$top=1");
                LiveEnv.Log("後片付けの後: " + after);
            }
            Assert.That(dropped, Is.True, "表を消せなかった");
        }

        static async Task InsertAsync(LiveSchema live)
        {
            var watch = Stopwatch.StartNew();
            var failures = 0;
            await Parallel.ForEachAsync(Enumerable.Range(1, RowCount), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (n, _) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Table)
                {
                    Content = new StringContent($"{{\"BulkID\":\"{Id(n)}\",\"Id\":\"{Id(n)}\",\"N\":{n}}}", System.Text.Encoding.UTF8, "application/json"),
                };
                using var response = await live.Raw.SendAsync(request);
                if ((int)response.StatusCode != 201) Interlocked.Increment(ref failures);
            });
            LiveEnv.Log($"{RowCount} 行の作成: {watch.Elapsed.TotalSeconds:F1} 秒・失敗 {failures}");
            Assert.That(failures, Is.Zero);
        }

        static async Task ReadAsync(LiveSchema live)
        {
            //生の OData: 1 ページの行数と nextLink の形・たどった合計
            var watch = Stopwatch.StartNew();
            var pages = new List<(int Rows, string? Next)>();
            var ids = new HashSet<string>();
            for (string? url = Table + "?$select=BulkID"; url != null;)
            {
                using var response = await live.Raw.GetAsync(url);
                Assert.That((int)response.StatusCode, Is.EqualTo(200), url);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var rows = json.RootElement.GetProperty("value");
                foreach (var row in rows.EnumerateArray()) ids.Add(row.GetProperty("BulkID").GetString()!);
                var next = json.RootElement.TryGetProperty("@odata.nextLink", out var n) ? n.GetString() : json.RootElement.TryGetProperty("@nextLink", out n) ? n.GetString() : null;
                pages.Add((rows.GetArrayLength(), next));
                url = next;
                if (pages.Count > 50) Assert.Fail("ページが多すぎる");
            }
            LiveEnv.Log($"生の読み出し: {pages.Count} ページ ({string.Join(",", pages.Select(e => e.Rows))})・重ならない Id {ids.Count}・{watch.Elapsed.TotalSeconds:F1} 秒");
            foreach (var p in pages.Where(e => e.Next != null)) LiveEnv.Log("nextLink: " + Uri.UnescapeDataString(p.Next!));

            watch.Restart();
            var count = await live.SendAsync(HttpMethod.Get, Table + "/$count");
            var countWithRows = await live.SendAsync(HttpMethod.Get, Table + "?$count=true&$top=1&$select=N");
            var deep = await live.SendAsync(HttpMethod.Get, Table + "?$orderby=N&$skip=10040&$top=5&$select=N");
            var deepNoTop = await live.SendAsync(HttpMethod.Get, Table + "?$orderby=N&$skip=10040&$select=N");
            var sum = await live.SendAsync(HttpMethod.Get, Table + "?$apply=aggregate(N with sum as s,N with countdistinct as c,N with max as m)");
            var groups = await live.SendAsync(HttpMethod.Get, Table + "?$apply=groupby((BulkID),aggregate(N with sum as s))");
            using (var json = JsonDocument.Parse(groups.Body))
            {
                var next = json.RootElement.TryGetProperty("@odata.nextLink", out var n) ? n.GetString() : null;
                LiveEnv.Log($"groupby((BulkID)) の 1 ページ: {(json.RootElement.TryGetProperty("value", out var v) ? v.GetArrayLength() : -1)} 組・nextLink {next}");
            }

            LiveEnv.Log($"生の件数・ページ・集計: {watch.Elapsed.TotalSeconds:F1} 秒");
            //コネクター: 列の名前 Id は FileMaker の OData では引用符で囲まないと 400 (-1002)。コネクターが囲むかを 1 回だけ確かめ、ほかは N だけで読む
            var reserved = await CatchAsync(() => new FileMakerConnector(live.NewConnection()).SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = Table, Where = new ConnectorCompareCondition { Column = new() { Name = "Id" }, Comparison = ConnectorComparison.Equal, Value = Id(1) } },
                Columns = new() { new() { Name = "Id" }, new() { Name = "N" } },
            }));
            LiveEnv.Log($"コネクターで列 Id を読む: {(reserved.Error == null ? string.Join(",", reserved.Result!.Rows.Select(e => string.Join("|", e))) : reserved.Error.GetType().Name + " " + (reserved.Error as FileMakerException)?.ErrorCode + " / " + reserved.Error.Message)}");

            //コネクター: 既定の MaxRows (10,000) では断る・20,000 なら全部・ページ読み・件数・集計
            var query = new ConnectorSelectQuery { Source = new() { TableName = Table }, Columns = new() { new() { Name = "N" } } };
            watch.Restart();
            var defaultConnector = new FileMakerConnector(live.NewConnection());
            Exception? overError = null;
            try
            {
                await defaultConnector.SelectAsync(query);
            }
            catch (Exception e)
            {
                overError = e;
            }
            LiveEnv.Log($"既定の MaxRows で全部を読む ({watch.Elapsed.TotalSeconds:F1} 秒): {overError?.GetType().Name} {(overError as FileMakerException)?.Kind} / {overError?.Message}");

            var wideRecorder = new RecordingHandler(LiveEnv.CreateHandler());
            var wide = new FileMakerConnector(live.NewConnection(s => { s.MaxRows = 20000; s.TimeoutSeconds = 300; }, wideRecorder));
            watch.Restart();
            var all = await wide.SelectAsync(query);
            LiveEnv.Log($"MaxRows 20,000 で全部を読む: {all.Rows.Count} 行・{watch.Elapsed.TotalSeconds:F1} 秒");
            foreach (var entry in wideRecorder.Entries) LiveEnv.Log(LiveEnv.Short(entry, 300));
            wideRecorder.Clear();
            watch.Restart();
            var pageRead = await CatchAsync(() => wide.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = Table },
                Columns = new() { new() { Name = "N" } },
                OrderBy = new() { new() { Column = new() { Name = "N" }, IsDescending = false } },
                Limit = 10,
                Offset = 10030,
                IncludeTotalCount = true,
            }));
            LiveEnv.Log($"ページ読み: {watch.Elapsed.TotalSeconds:F1} 秒 {(pageRead.Error == null ? "" : pageRead.Error.Message)}");
            foreach (var entry in wideRecorder.Entries) LiveEnv.Log(LiveEnv.Short(entry, 600));
            wideRecorder.Clear();
            var page = pageRead.Result ?? new ConnectorSelectResult();
            LiveEnv.Log($"ページ (10 行・10,030 行目から): {string.Join(",", page.Rows.Select(e => e[0]))}・全件 {page.TotalCount}");
            var aggregateRead = await CatchAsync(() => wide.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new() { TableName = Table },
                Measures = new() { new() { Function = AggregateFunction.Count }, new() { Function = AggregateFunction.Sum, Column = new() { Name = "N" } } },
            }));
            var aggregate = aggregateRead.Result ?? new ConnectorAggregateResult { Rows = new() { new() } };
            if (aggregateRead.Error != null) LiveEnv.Log("コネクターの集計: " + aggregateRead.Error.Message);
            LiveEnv.Log($"コネクターの集計: {string.Join(",", aggregate.Rows.SelectMany(e => e.MeasureValues))}・TotalCount {aggregate.TotalCount}");
            watch.Restart();
            var grouped = await CatchAsync(() => wide.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new() { TableName = Table },
                Groups = new() { new() { Column = new() { Name = "N" } } },
                Measures = new() { new() { Function = AggregateFunction.Sum, Column = new() { Name = "N" } } },
            }));
            foreach (var entry in wideRecorder.Entries) LiveEnv.Log(LiveEnv.Short(entry, 400));
            LiveEnv.Log($"コネクターの集計 (N ごと = {RowCount} 組・{watch.Elapsed.TotalSeconds:F1} 秒): {(grouped.Error == null ? $"{grouped.Result!.Rows.Count} 組・GroupCount {grouped.Result.GroupCount}" : grouped.Error.Message)}");

            var expectedSum = (decimal)RowCount * (RowCount + 1) / 2;
            Assert.Multiple(() =>
            {
                Assert.That(ids, Has.Count.EqualTo(RowCount), "生の nextLink をたどった行");
                Assert.That(count.Body.Trim(), Is.EqualTo(RowCount.ToString(CultureInfo.InvariantCulture)), "$count");
                Assert.That(countWithRows.Body, Does.Contain($"\"@odata.count\": {RowCount}").Or.Contain($"\"@odata.count\":{RowCount}").Or.Contain($"\"@count\": {RowCount}"), "$count=true");
                Assert.That(deep.Body, Does.Contain("10041").And.Contain("10045"), "深い $skip");
                Assert.That(sum.Body, Does.Contain(expectedSum.ToString(CultureInfo.InvariantCulture)), "$apply の合計");
                Assert.That((overError as FileMakerException)?.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest), "既定の MaxRows を超えたら断る");
                Assert.That(all.Rows.Count, Is.EqualTo(RowCount), "MaxRows 20,000");
                Assert.That(all.Rows.Select(e => Convert.ToDecimal(e[0], CultureInfo.InvariantCulture)).Distinct().Count(), Is.EqualTo(RowCount), "重ならない");
                Assert.That(reserved.Error, Is.Null, "列 Id (FileMaker の OData の予約語) を読む");
                Assert.That(page.Rows.Select(e => Convert.ToDecimal(e[0], CultureInfo.InvariantCulture)), Is.EqualTo(Enumerable.Range(10031, 10).Select(e => (decimal)e)), "ページ");
                Assert.That(page.TotalCount, Is.EqualTo(RowCount), "ページの全件");
                Assert.That(aggregate.Rows.Single().MeasureValues.Select(e => Convert.ToDecimal(e, CultureInfo.InvariantCulture)), Is.EqualTo(new[] { (decimal)RowCount, expectedSum }), "コネクターの集計");
                Assert.That(grouped.Error, Is.Null, "N ごとの集計");
                Assert.That(grouped.Result?.GroupCount, Is.EqualTo(RowCount), "N ごとの集計の組の数");
            });
        }

        static async Task<(T? Result, Exception? Error)> CatchAsync<T>(Func<Task<T>> action) where T : class
        {
            try
            {
                return (await action(), null);
            }
            catch (Exception e)
            {
                return (null, e);
            }
        }
    }
}
