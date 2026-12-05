using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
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
            designerEnvironment.AddCustomDesignCheckHandler(() => CheckMetadata(designerEnvironment));
        }

        //メタ情報が無い (表が 1 つも読めない) FileMaker のデータソースを使うモジュールがあれば、直し方を伝える
        //(本体のチェックは「テーブルが存在しません」とだけ言うので、何をすればよいかが分からない)
        static List<DesignCheckInfo> CheckMetadata(DesignerEnvironment environment)
        {
            var result = new List<DesignCheckInfo>();
            if (string.IsNullOrEmpty(GetProjectDirectory())) return result;
            var used = environment.GetDesignData().Modules.ToList().Select(e => e.DataSourceName).ToHashSet();
            foreach (var dataSource in environment.GetDesignerSettings().DataSources)
            {
                var settings = ReadSettings(dataSource, out var error);
                if (!used.Contains(dataSource.Name)) continue;
                if (error != null) { result.Add(CreateSettingsError(dataSource.Name, error)); continue; }
                if (settings == null) continue;
                if (0 < environment.GetDbInfo(dataSource.Name).Count) continue;
                result.Add(new AppSettingsDesignCheckInfo
                {
                    Message = IsJapanese
                        ? $"FileMaker のデータソース '{dataSource.Name}' のメタ情報がありません。メニューの Tools > FileMaker のメタ情報を更新 を実行してください。"
                        : $"There is no FileMaker metadata for the data source '{dataSource.Name}'. Run Tools > Update FileMaker Metadata.",
                });
            }
            return result;
        }

        //データソースの設定を読む。FileMaker のデータソースでなければ null。接続文字列が誤っていれば null を返し、error に理由 (検証の文言。API キー・パスワード・鍵は入らない)
        static FileMakerConnectionSettings? ReadSettings(DataSource dataSource, out string? error)
        {
            error = null;
            try
            {
                var settings = FileMakerConnectionSettings.FromDataSource(dataSource);
                //必須の項目・URL などの検証も通す (接続を作ると検証される)
                if (settings != null) FileMakerConnection.FromDataSources([dataSource]);
                return settings;
            }
            catch (FileMakerException e)
            {
                error = e.Message;
                return null;
            }
        }

        static DesignCheckInfo CreateSettingsError(string dataSourceName, string error)
            => new AppSettingsDesignCheckInfo
            {
                Message = IsJapanese
                    ? $"FileMaker のデータソース '{dataSourceName}' の接続文字列に誤りがあります: {error}"
                    : $"The connection string of the FileMaker data source '{dataSourceName}' is invalid: {error}",
            };

        //接続文字列が誤っているデータソースは飛ばす (例外にするとプロジェクトを開いた時点でデザイナが止まる。誤りはデザインチェックとメタ情報の更新で伝える)
        static List<FileMakerConnection> GetValidConnections(IEnumerable<DataSource> dataSources)
        {
            var list = new List<FileMakerConnection>();
            foreach (var dataSource in dataSources)
            {
                if (ReadSettings(dataSource, out _) != null) list.AddRange(FileMakerConnection.FromDataSources([dataSource]));
            }
            return list;
        }

        /// <summary>
        /// デザイナ用の FileMaker のコネクター (IDbAccessorFactory の実装で、DbAccessor の Connectors に渡す)。dataSources のうち FileMaker のデータソースごとに 1 つ。
        /// FileMaker の表の定義はプロジェクトのメタ情報のファイル (サーバー専用ファイル) から読む。プロジェクトを開いていなければ FileMaker の $metadata を読む。
        /// </summary>
        public static IDataSourceConnector[] CreateConnectors(IEnumerable<DataSource> dataSources)
        {
            var directory = GetProjectDirectory();
            var metadataFile = string.IsNullOrEmpty(directory) ? null : FileMakerMetadataFile.FromProject(directory);
            return GetValidConnections(dataSources).Select(e => (IDataSourceConnector)new FileMakerConnector(e, metadataFile)).ToArray();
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
