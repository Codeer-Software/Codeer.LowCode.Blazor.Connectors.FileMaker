using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Designer.Views.Windows;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Designer
{
    public static class FileMakerDesignerInitializer
    {
        const string Prefix = "Codeer.LowCode.Blazor.Connectors.FileMaker.Designer.SpecDocs.";

        static DesignerEnvironment? _environment;

        static bool IsJapanese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        /// <summary>
        /// FileMaker のモジュールを設計するための AI 用の仕様ドキュメントを登録する (ai-refresh が _specs/FileMaker.md に書き出す)。
        /// デザイナのアプリの OnStartup で、base.OnStartup(e) より前に呼ぶ。
        /// これを呼ぶと、<see cref="CreateConnectors"/> のコネクターは FileMaker の表の定義を、プロジェクトのサーバー専用ファイルに保存したファイルから読む
        /// (FileMaker に取りに行くのは Tools のメニューで更新したときだけ。headless の CLI でも同じ)。
        /// </summary>
        public static void Initialize(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            //オブジェクトフィールドのフィールドをツールボックスに出す (本体は読み込み済みのアセンブリからフィールドの型を探す)
            FileMakerFieldsInitializer.Initialize();
            var assembly = typeof(FileMakerDesignerInitializer).Assembly;
            foreach (var name in assembly.GetManifestResourceNames()
                         .Where(e => e.StartsWith(Prefix, StringComparison.Ordinal) && e.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(e => e, StringComparer.Ordinal))
            {
                SpecDocCatalog.RegisterEmbedded(assembly, name);
            }
        }

        /// <summary>
        /// メニュー Tools &gt; FileMaker のメタ情報を更新 を足す。デザイナのアプリの OnStartup で、base.OnStartup(e) の後に呼ぶ。
        /// </summary>
        public static void Setup(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            designerEnvironment.AddMainMenu(() => UpdateMetadata(designerEnvironment), "Tools",
                IsJapanese ? "FileMaker のメタ情報を更新" : "Update FileMaker Metadata");
        }

        /// <summary>
        /// デザイナ用の FileMaker のコネクター (IDbAccessorFactory の実装で、DbAccessor の Connectors に渡す)。dataSources のうち FileMaker のデータソースごとに 1 つ。
        /// FileMaker の表の定義はプロジェクトのメタ情報のファイル (サーバー専用ファイル) から読む。プロジェクトを開いていなければ FileMaker の $metadata を読む。
        /// </summary>
        public static IDataSourceConnector[] CreateConnectors(IEnumerable<DataSource> dataSources)
        {
            var directory = GetProjectDirectory();
            var metadataFile = string.IsNullOrEmpty(directory) ? null : FileMakerMetadataFile.FromProject(directory);
            return FileMakerConnection.FromDataSources(dataSources).Select(e => (IDataSourceConnector)new FileMakerConnector(e, metadataFile)).ToArray();
        }

        static string? GetProjectDirectory()
        {
            if (_environment == null) return null;
            try
            {
                return _environment.CurrentFileDirectory;
            }
            catch (NullReferenceException)
            {
                //プロジェクトを開いていない
                return null;
            }
        }

        static async void UpdateMetadata(DesignerEnvironment environment)
        {
            try
            {
                var directory = GetProjectDirectory();
                if (string.IsNullOrEmpty(directory)) return;

                var connections = FileMakerConnection.FromDataSources(environment.GetDesignerSettings().DataSources);
                if (connections.Count == 0)
                {
                    environment.ShowToast(IsJapanese ? "FileMaker のデータソースがありません。" : "There is no FileMaker data source.", false);
                    return;
                }
                foreach (var connection in connections) await FileMakerMetadataFile.UpdateAsync(connection, directory);

                environment.RefreshDatabase();
                environment.ShowToast(IsJapanese ? "FileMaker のメタ情報を更新しました。" : "FileMaker metadata has been updated.", true);
            }
            catch (Exception e)
            {
                MessageWindow.Show(e.Message, "Error");
            }
        }
    }
}
