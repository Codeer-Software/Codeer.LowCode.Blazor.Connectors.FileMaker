using Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Drivers;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Harness
{
    /// <summary>モックと実物のテストで共通の手順と読み取り。</summary>
    public static class DesignerSteps
    {
        public static readonly string[] UpdateMenu = { "FileMaker のメタ情報を更新", "Update FileMaker Metadata" };
        public static readonly string[] UpdatedMessage = { "FileMaker のメタ情報を更新しました。", "FileMaker metadata has been updated." };
        public static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(120);

        /// <summary>Tools &gt; FileMaker のメタ情報を更新 を押して、成功のトーストを待つ。</summary>
        public static void UpdateMetadata(DesignerDriver designer, TimeSpan? timeout = null)
        {
            var previous = designer.CurrentToast;
            designer.ClickExtensionMenu(UpdateMenu);
            var toast = designer.WaitForNewToast(previous, timeout ?? DesignerDriver.DefaultTimeout);
            Assert.That(toast.IsSuccess, Is.True, toast.Message);
            Assert.That(UpdatedMessage, Does.Contain(toast.Message));
        }

        /// <summary>
        /// デザイナを通さずに、同じ処理 (FileMakerMetadataFile.UpdateAsync) で <paramref name="directory"/> にメタ情報のファイルを書く (期待値)。書いたファイルのパスを返す。
        /// </summary>
        public static async Task<string> WriteMetadataDirectlyAsync(string connectionString, string directory)
        {
            var connection = FileMakerConnection.FromDataSources(new[]
            {
                new DataSource { Name = DesignProject.DataSourceName, DataSourceType = DataSourceType.Connector, ConnectionString = connectionString },
            }).Single();
            await FileMakerMetadataFile.UpdateAsync(connection, directory);
            return Path.Combine(directory, "ServerFiles", $"filemaker.{DesignProject.DataSourceName}.metadata.json");
        }

        public static DesignerDriver.TableInfo Table(List<DesignerDriver.TableInfo> tables, string name)
            => tables.Single(e => e.Name == name);

        public static DesignerDriver.ColumnInfo Column(DesignerDriver.TableInfo table, string name)
            => table.Columns.Single(e => e.Name == name);

        public sealed record FieldInfo(string Type, bool IsRequired);

        /// <summary>DbColumn → フィールド (型の短い名前)。</summary>
        public static Dictionary<string, FieldInfo> Fields(JsonElement module)
        {
            var result = new Dictionary<string, FieldInfo>();
            foreach (var field in module.GetProperty("Fields").EnumerateArray())
            {
                if (!field.TryGetProperty("DbColumn", out var dbColumn) || dbColumn.ValueKind != JsonValueKind.String) continue;
                var type = field.GetProperty("TypeFullName").GetString()!.Split('.').Last();
                var isRequired = field.TryGetProperty("IsRequired", out var required) && required.ValueKind == JsonValueKind.True;
                result[dbColumn.GetString()!] = new FieldInfo(type, isRequired);
            }
            return result;
        }
    }
}
