namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>FileMaker のアカウントの確認の結果の種類。</summary>
    public enum FileMakerAccountStatus
    {
        /// <summary>アカウントとパスワードでこのファイルに入れた。</summary>
        Succeeded,
        /// <summary>アカウントかパスワードが違う (FileMaker が 401 / 403 を返した・入力が空)。</summary>
        InvalidCredentials,
        /// <summary>確かめられなかった (FileMaker に届かない・ファイルが無い・アカウントを返すスクリプトが失敗した など)。</summary>
        Failed,
    }

    /// <summary><see cref="FileMakerConnection.VerifyAccountAsync"/> の結果。パスワードは入らない。</summary>
    public sealed class FileMakerAccountResult
    {
        FileMakerAccountResult(FileMakerAccountStatus status, string accountName, string? privilegeSetName, string message)
        {
            Status = status;
            AccountName = accountName;
            PrivilegeSetName = privilegeSetName;
            Message = message;
        }

        public FileMakerAccountStatus Status { get; }

        public bool Succeeded => Status == FileMakerAccountStatus.Succeeded;

        /// <summary>アカウント名 (アカウントを返すスクリプトを使えばその値、使わなければ入力された名前)。成功しなければ空。</summary>
        public string AccountName { get; }

        /// <summary>権限セットの名前 (アカウントを返すスクリプトが返したとき)。無ければ null。</summary>
        public string? PrivilegeSetName { get; }

        /// <summary>失敗の理由 (ログ用。利用者に見せる文言ではない)。成功なら空。</summary>
        public string Message { get; }

        internal static FileMakerAccountResult Success(string accountName, string? privilegeSetName) => new(FileMakerAccountStatus.Succeeded, accountName, privilegeSetName, string.Empty);
        internal static FileMakerAccountResult Invalid(string message) => new(FileMakerAccountStatus.InvalidCredentials, string.Empty, null, message);
        internal static FileMakerAccountResult Fail(string message) => new(FileMakerAccountStatus.Failed, string.Empty, null, message);
    }
}
