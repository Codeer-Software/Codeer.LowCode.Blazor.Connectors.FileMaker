using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Harness
{
    /// <summary>
    /// テスト 1 つ分の一時フォルダ: Example/Design の写し (リポジトリのものは書き換えない) と、Main (ログインするユーザーの表) の SQLite。
    /// 写しの designer.settings.Development.json (接続文字列) はテストが書く。リポジトリの designer.settings.Development.json は写さない。
    /// </summary>
    public sealed class DesignProject : IDisposable
    {
        public const string DataSourceName = "FileMaker";

        public string Root { get; }
        public string Directory { get; }
        public string ProjectFile => Path.Combine(Directory, "app.clprj");
        //メタ情報のファイルはプロジェクトのサーバー専用ファイル
        public string MetadataFile => Path.Combine(Directory, "ServerFiles", $"filemaker.{DataSourceName}.metadata.json");
        public string DevelopmentSettingsFile => Path.Combine(Directory, "designer.settings.Development.json");
        public string MainDatabase => Path.Combine(Root, "main.db");

        /// <summary>Source フォルダ (Source/&lt;テスト&gt;/bin/&lt;構成&gt;/&lt;TFM&gt;/ から 4 つ上)。</summary>
        public static string SourceDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

        public static string ExampleDesignDirectory => Path.Combine(SourceDirectory, "Example", "Design");

        /// <summary>リポジトリのメタ情報のファイル (写しの元)。</summary>
        public static string ExampleMetadataFile => Path.Combine(ExampleDesignDirectory, "ServerFiles", $"filemaker.{DataSourceName}.metadata.json");

        /// <param name="fileMakerConnectionString">写しのデザイナの設定に書く FileMaker の接続文字列。</param>
        public DesignProject(string fileMakerConnectionString)
        {
            Root = Path.Combine(Path.GetTempPath(), "FileMakerDesignerTest", Guid.NewGuid().ToString("N"));
            //フォルダ名はデザイナのタイトル (": Design") で開けたことを確かめるのに使う
            Directory = Path.Combine(Root, "Design");
            CopyDesign(ExampleDesignDirectory, Directory);
            CreateMainDatabase();
            WriteDevelopmentSettings(fileMakerConnectionString);
        }

        static void CopyDesign(string from, string to)
        {
            System.IO.Directory.CreateDirectory(to);
            foreach (var file in System.IO.Directory.GetFiles(from))
            {
                //接続文字列 (手元の設定) は写さない。テストが書く
                if (string.Equals(Path.GetFileName(file), "designer.settings.Development.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
            foreach (var directory in System.IO.Directory.GetDirectories(from))
            {
                var name = Path.GetFileName(directory);
                //エディタの状態 (前回開いていたタブ) は写さない
                if (string.Equals(name, ".ide", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDesign(directory, Path.Combine(to, name));
            }
        }

        void CreateMainDatabase()
        {
            var sql = File.ReadAllText(Path.Combine(SourceDirectory, "Example", "Data", "main.sql"));
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = MainDatabase, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
        }

        /// <summary>写しの designer.settings.Development.json を書く (Main = 一時フォルダの SQLite・FileMaker = 渡した接続文字列)。</summary>
        public void WriteDevelopmentSettings(string fileMakerConnectionString)
        {
            var node = new JsonObject
            {
                ["ConnectionStrings"] = new JsonObject
                {
                    ["Main"] = $"Data Source={MainDatabase.Replace('\\', '/')};",
                    [DataSourceName] = fileMakerConnectionString,
                },
            };
            File.WriteAllText(DevelopmentSettingsFile, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        /// <summary>写しの designer.settings.Development.json を消す (接続文字列にパスワードがあるため。失敗しても投げない)。</summary>
        public void DeleteDevelopmentSettings()
        {
            try
            {
                if (File.Exists(DevelopmentSettingsFile)) File.Delete(DevelopmentSettingsFile);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>前回開いていたタブの復元を止める。</summary>
        public void CleanIdeState()
        {
            var ide = Path.Combine(Directory, ".ide");
            if (System.IO.Directory.Exists(ide)) System.IO.Directory.Delete(ide, true);
        }

        public void Dispose()
        {
            DeleteDevelopmentSettings();
            try
            {
                if (System.IO.Directory.Exists(Root)) System.IO.Directory.Delete(Root, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
