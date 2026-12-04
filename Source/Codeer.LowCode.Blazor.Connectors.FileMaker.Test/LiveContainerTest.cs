using System.Text;
using System.Text.Json;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test;

[Explicit("Products 表とカタログ列を持つ検証用の FileMaker Server が必要")]
[Category("Live")]
public class LiveContainerTest
{
    [Test]
    public async Task MIME未指定の添付でファイル名とバイト列を保存できる()
    {
        var settings = LiveEnv.CreateSettings(LiveEnv.RequirePassword());
        var connection = new FileMakerConnection(settings, LiveEnv.CreateHandler());
        var connector = new FileMakerConnector(connection);
        var code = "CLB-FILE-" + Guid.NewGuid().ToString("N");
        var key = new ConnectorColumnValue { ColumnName = "ProductCode", Value = code };
        var bytes = Encoding.UTF8.GetBytes("CLB FileMaker 添付");
        var attachment = JsonSerializer.Serialize(new { Name = "probe.txt", Base64 = Convert.ToBase64String(bytes) });

        var insert = new ConnectorInsertCommand
        {
            TableName = "Products",
            KeyColumnNames = new() { "ProductCode" },
            Values = new() { key, new() { ColumnName = "ProductName", Value = "添付テスト" } },
        };
        await connector.InsertAsync(insert);
        try
        {
            var updated = await connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Products",
                Key = new() { key },
                Values = new() { new() { ColumnName = "カタログ", Value = attachment } },
            });
            Assert.That(updated.IsUpdated, Is.True);
            var file = await connection.ReadContainerAsync("Products", "'" + code + "'", "カタログ");
            Assert.That(file, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(file!.FileName, Is.EqualTo("probe.txt"));
                Assert.That(file.Content, Is.EqualTo(bytes));
            });
        }
        finally
        {
            await connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "Products", Key = new() { key } });
        }
    }
}
