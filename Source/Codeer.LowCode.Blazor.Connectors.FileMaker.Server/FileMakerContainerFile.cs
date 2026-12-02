namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>オブジェクトフィールドのファイル (<see cref="FileMakerContainers.GetContainerAsync"/> の結果)。</summary>
    public sealed class FileMakerContainerFile
    {
        internal FileMakerContainerFile(string fileName, byte[] content)
        {
            FileName = fileName;
            Content = content;
        }

        /// <summary>
        /// ファイル名。FileMaker の応答の Content-Disposition にあればその名前、無ければ「フィールド名 + 応答の Content-Type から決めた拡張子」。
        /// 応答のヘッダに入れるときはホストが安全な形にする。
        /// </summary>
        public string FileName { get; }

        /// <summary>中身。</summary>
        public byte[] Content { get; }
    }
}
