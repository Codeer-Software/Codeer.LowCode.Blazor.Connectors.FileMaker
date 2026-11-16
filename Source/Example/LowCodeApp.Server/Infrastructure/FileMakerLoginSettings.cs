namespace LowCodeApp.Server.Infrastructure
{
    /// <summary>
    /// FileMaker のアカウントでのログイン (appsettings の FileMakerLogin)。DataSourceName が空なら使わない。
    /// FileMaker が確かめたアカウント名を、ユーザーモジュールの LoginAccountContractField の ExternalLoginName (空なら LoginName) の列と突き合わせる。
    /// ログインのあとのデータの読み書きは、データソースの接続文字列のアカウント (連携用) のまま。
    /// </summary>
    public class FileMakerLoginSettings
    {
        /// <summary>アカウントを確かめる FileMaker のデータソースの名前。</summary>
        public string DataSourceName { get; set; } = string.Empty;

        /// <summary>アカウント名と権限セットを返すスクリプトの名前 (Exit Script で {"accountName": ..., "privilegeSetName": ...})。空なら入力されたアカウント名で突き合わせる。</summary>
        public string IdentityScript { get; set; } = string.Empty;

        public bool IsEnabled => !string.IsNullOrEmpty(DataSourceName);
    }
}
