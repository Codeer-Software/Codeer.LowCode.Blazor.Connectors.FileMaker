using Codeer.LowCode.Blazor.Repository.Data;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker
{
    /// <summary>
    /// オブジェクトフィールドのフィールドのデータ。Value は JSON のオブジェクトの文字。
    /// 読んだ値は {} (一覧・詳細ではファイルがあるかも読まないので分からない)。読み直さない保存の後は {"HasFile":true,"Name":...} / {"HasFile":false}。
    /// 保存で送る値は {"Name","ContentType","Base64"} (差し替え) か {"Deleted":true} (消す)。
    /// </summary>
    public class FileMakerContainerFieldData() : ValueFieldDataBase<string>(typeof(FileMakerContainerFieldData).FullName!), ICloneable<FileMakerContainerFieldData>
    {
        public FileMakerContainerFieldData Clone() => (FileMakerContainerFieldData)MemberwiseClone();
    }
}
