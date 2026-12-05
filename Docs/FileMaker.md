# FileMaker コネクター

Claris FileMaker Server がホストするファイルの表を、Codeer.LowCode.Blazor のデータソースとして扱うためのライブラリです。
モジュールを FileMaker の表に結び付けると、いつもの一覧・検索・詳細・保存の操作がそのまま FileMaker の読み書きになります。
URL・JSON・SQL を手で書く必要はありません。

- 一覧・検索・件数・集計・作成・更新・削除: FileMaker の OData API
- FileMaker のスクリプトの実行 (ボタンから)・値一覧の取り込み (デザイナ)・FileMaker のアカウントでのアプリへのログイン
- 認証: FileMaker のファイルのアカウント (Basic 認証。要求ごとに送るので、セッションの管理はありません)

> この版は実物の FileMaker Server での動作確認がまだ済んでいません (HTTP の偽物と、手元で動くモックを相手にしたテストだけ)。
> 実物で使う前に、検証用の FileMaker Server で動作を確かめてください。

FileMaker Server が無いうちは、手元で動く FileMaker のモックで、モジュールの作成から一覧・保存までを試せます ([FileMakerMock.md](FileMakerMock.md))。

## 使い方の流れ

1. FileMaker 側で OData を使えるようにする
2. アプリとデザイナに FileMaker のデータソースを書く
3. アプリとデザイナにコネクターを組み込む (1 行ずつ)
4. デザイナで、DB のテーブルと同じ手順で FileMaker の表からモジュールを作る

## 1. FileMaker 側の準備

- **OData を有効にする**: FileMaker Server の Admin Console で OData を有効にします
- **連携用のアカウントを作る**: 対象のファイルに、アプリがつなぐためのアカウントを作ります。そのアカウントの権限セットで、拡張アクセス権 `fmodata` を有効にします
- **アクセス権を絞る**: 権限セットで、アプリから扱う表・フィールド・レコードだけを読み書きできるようにします。
  コネクターは、そのアカウントで OData に公開されている表を全部見ます (表を設定で並べることはしません)。見せたくない表はアクセス権で外してください
- **https**: FileMaker Server に正しい SSL 証明書を入れ、`https://` でつながるようにします (パスワードを要求ごとに送るため、コネクターは手元のモック以外への `http://` の接続を受け付けません)。
  証明書を入れられず、FileMaker Server の既定の自己署名の証明書のまま使うときは、接続文字列に `CertificateThumbprint` を書きます (下の「自己署名の証明書のとき」)

FileMaker で実行される主体は、この連携用のアカウントです。アプリにログインした利用者ごとの権限は、モジュールの権限設定で決めます。

## 2. データソース

アプリの `appsettings.json` とデザイナの設定の DataSources に、DB と同じ並びで書きます。`ConnectionString` を `Provider=FileMaker;` で始めたものが FileMaker のデータソースです。

```json
{
  "DataSources": [
    {
      "Name": "FileMaker",
      "DataSourceType": "Connector",
      "ConnectionString": "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=clb_api;Password=xxxxxxxx"
    }
  ]
}
```

`DataSourceType` は `Connector` にします (データベースではないデータソースの種別です)。FileMaker の接続かどうかは `ConnectionString` の `Provider=FileMaker` で見分けます。

| キー | 必須 | 内容 |
|---|---|---|
| `Provider` | ○ | `FileMaker` |
| `Host` | ○ | FileMaker Server の URL (`https://` で始める)。`http://` は、このマシン自身 (`localhost`・`127.0.0.1`) で動かすモックのときだけ使えます。リダイレクトには従わないので、転送された先の最終の URL を書きます (リダイレクトを返す中継の手前には置けません) |
| `Database` | ○ | ファイル名 (拡張子 `.fmp12` は付けない) |
| `User` | ○ | `fmodata` の拡張アクセス権を持つアカウント |
| `Password` | ○ | そのアカウントのパスワード |
| `MaxRows` | | 件数を絞らない読み出しで受け取る行の上限。既定 10000。超えると (黙って切り捨てずに) エラーになります |
| `TimeoutSeconds` | | 1 回の要求のタイムアウト (秒)。既定 100。2147483 より大きいとエラー |
| `CertificateThumbprint` | | 信頼するサーバー証明書の拇印 (SHA-256 の 64 桁か SHA-1 の 40 桁の 16 進。`:` と空白は無視・大文字小文字は問わない)。FileMaker Server が自己署名の証明書のときだけ書きます (下の「自己署名の証明書のとき」)。省略すると OS の証明書の検証だけです |

パスワードは DB の接続文字列と同じ扱いにしてください (デザインのファイルやリポジトリに入れない。運用環境では環境変数やシークレットストアから渡す)。

### 自己署名の証明書のとき

FileMaker Server は、正式な証明書を入れるまで既定の自己署名の証明書 (`Claris Self Signed Certificate`) を使います。この証明書は OS の検証に通らないので、そのままではつながりません
(エラーは `ServiceUnavailable`。下の「エラー」)。社内のネットワークなどで正式な証明書を入れられないときは、その証明書の拇印を `CertificateThumbprint` に書きます。

```
Provider=FileMaker;Host=https://fms.example.local;Database=Sales;User=clb_api;Password=xxxxxxxx;CertificateThumbprint=<拇印>
```

- OS の検証に通る証明書は、今までどおりそのまま通ります。通らないときだけ、サーバーの証明書の拇印が `CertificateThumbprint` と一致すれば信頼します
- 拇印の違う証明書は拒否します (パスワードを送る前に止まります)。証明書の検証を無効にする設定はありません (つなぎ先になりすましたサーバーに連携用のアカウントのパスワードが渡らないように、信頼するのは指定した 1 枚だけです)
- 桁数・文字が正しくない拇印は、接続を作るときにエラーになります
- FileMaker Server の証明書を入れ替えた・作り直したら、拇印も書き換えます (書き換えるまでつながりません)。正式な証明書に入れ替えたら、`CertificateThumbprint` は消してかまいません
- 連携用の接続と、FileMaker のアカウントでのログインの確認 (下の「FileMaker のアカウントでのログイン」) の両方に効きます

拇印の調べ方 (どれも、アプリを動かすマシンから FileMaker Server へつないで、相手が出す証明書を見ます。証明書の作り直しに備えて、FileMaker Server の管理者に拇印を確かめてもらうとより確実です):

- PowerShell (SHA-256。`fms.example.local` を FileMaker Server のホスト名に):
  ```powershell
  $tcp = [System.Net.Sockets.TcpClient]::new('fms.example.local', 443)
  $ssl = [System.Net.Security.SslStream]::new($tcp.GetStream(), $false, { $true })
  $ssl.AuthenticateAsClient('fms.example.local')
  [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($ssl.RemoteCertificate).GetCertHashString('SHA256')
  $ssl.Dispose(); $tcp.Dispose()
  ```
- openssl (SHA-256):
  ```
  openssl s_client -connect fms.example.local:443 -servername fms.example.local </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256
  ```
  `SHA256 Fingerprint=AB:CD:...` の `=` より後ろをそのまま書けます (`:` は無視します)
- ブラウザ: `https://<ホスト名>/` を開き、アドレスバーの警告から証明書を表示して、「拇印」(SHA-1) か「SHA-256 フィンガープリント」を写します

## 3. 組み込み

| プロジェクト | パッケージ |
|---|---|
| アプリ (サーバー) | `Codeer.LowCode.Blazor.Connectors.FileMaker.Server` |
| デザイナ | `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` |
| アプリ (クライアント)。オブジェクトフィールドを画面で扱うときだけ | `Codeer.LowCode.Blazor.Connectors.FileMaker` (下の「オブジェクトフィールド」) |

### アプリ (サーバー)

`ModuleDataIO` に渡す `DbAccessor` に、FileMaker のコネクター (`FileMakerConnector`) を渡します (`Connectors`)。

```csharp
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;

var metadataFile = FileMakerMetadataFile.FromDeployedDesign(SystemConfig.Instance.DesignFileDirectory);
DbAccess = new DbAccessor(SystemConfig.Instance.DataSources)
{
    Connectors = FileMakerConnection.FromDataSources(SystemConfig.Instance.DataSources).Select(e => new FileMakerConnector(e, metadataFile)).ToArray(),
};
ModuleDataIO = new CustomizedModuleDataIO(Design.DesignData, this, DbAccess, TemporaryFileManager);
```

ほかのコネクター (NetSuite など) も使うときは、同じ `Connectors` の配列に並べます。
`FileMakerConnector` の 2 つ目の引数で、表の定義 (メタ情報) を配られたデザインから読みます (下の「メタ情報はファイルから読む」)。
2 つ目の引数を省くと、アプリは動き始めてから最初の 1 回 FileMaker の `$metadata` を読み、動いている間持ち続けます (FileMaker でフィールドを変えたらアプリの再起動が要ります)。

### デザイナ

`IDbAccessorFactory` の実装で、`DbAccessor` に FileMaker のコネクターを渡します。

```csharp
using Codeer.LowCode.Blazor.Connectors.FileMaker.Designer;

public class DbAccessorFactory : IDbAccessorFactory
{
    public IDbAccessor Create(DataSource[] dataSources)
        => new DbAccessor(dataSources) { Connectors = FileMakerDesignerInitializer.CreateConnectors(dataSources) };
}
```

デザイナのアプリの `OnStartup` に 2 行足します。

```csharp
protected override void OnStartup(StartupEventArgs e)
{
    FileMakerDesignerInitializer.Initialize(DesignerEnvironment);   //base.OnStartup より前
    base.OnStartup(e);
    FileMakerDesignerInitializer.Setup(DesignerEnvironment);        //base.OnStartup の後
}
```

FileMaker 以外のデータソースは、`DbAccessor` がこれまでどおり処理します。

組み込んだデザイナの見本は [Source/Example/LowCodeApp.Designer](../Source/Example/LowCodeApp.Designer) にあります (`App.xaml.cs` と `DbAccessorFactory.cs`)。

### メタ情報はファイルから読む

デザイナとアプリは、FileMaker の表の定義 (メタ情報) をファイル `filemaker.<データソース名>.metadata.json` から読みます。
ファイルはデザインのプロジェクトの**サーバー専用ファイル** (ServerFiles) に置かれ、デザインと一緒にアプリへ配られます (画面には送られません)。
デザイナもアプリも、動いている間に FileMaker へ表の定義を取りに行くことはありません。

- **取り込み・更新**: デザイナのメニュー **Tools > FileMaker のメタ情報を更新**。表とフィールドの定義を FileMaker から取り直してファイルに保存します。
  最初の 1 回と、FileMaker 側で表・フィールド・アクセス権を変えたときに実行してください。ファイルが無いうちは、FileMaker の表はデザイナに出ません
- **ファイルが無いとき**: FileMaker のデータソースを使うモジュールがあるのにメタ情報のファイルが無い (表が 1 つも読めない) と、デザインチェックにモジュールごとの「テーブル … が存在しません」と一緒に
  「FileMaker のデータソース '<データソース名>' のメタ情報がありません。メニューの Tools > FileMaker のメタ情報を更新 を実行してください。」が出ます。メニューで更新すれば、どちらの指摘も消えます。
  この案内はデータソースごとに 1 件で、位置の欄は空です (ダブルクリックすると全体設定のタブが開きます)
- **接続文字列が誤っているとき** (必須の項目が無い・書き方の誤りなど): デザイナはそのままプロジェクトを開けます (開いたときに「データベース '<データソース名>' へ接続できません。」のトーストが出て、そのデータソースの表は出ません)。デザインチェックに
  「FileMaker のデータソース '<データソース名>' の接続文字列に誤りがあります: <理由>」が出ます (理由は誤っている項目と書き方。パスワード・API キー・鍵などの秘密は出ません)。このときメタ情報の案内は出ません。
  メニューの更新も同じ理由のエラーのメッセージになります。接続文字列を直してから更新してください
- **アプリへの反映**: 更新したら、デザインをいつもどおりデプロイします。アプリは新しいデザインに入ったファイルを次の要求から使います (再起動は要りません)
- **中身**: 表とフィールドの名前・型・主キー・読み取り専用かどうか・フィールドに付いた値一覧の名前と、値一覧 (下の「値一覧」) だけです。接続の情報やパスワードは入りません。
  デザインのファイルと一緒にリポジトリへ入れておけば、FileMaker Server に接続できない環境でもデザインできます
- ファイル名のデータソース名は、文字 (日本語などの文字も含みます)・数字・`_`・`-`・`.` 以外の文字 (空白・`/`・`:` など) を `_` にしたものです
- モジュールが使う表がファイルに無いと、アプリはエラーになります (メタ情報を更新してデプロイし直すよう案内が出ます)
- 更新に失敗したときは、前のファイルがそのまま残ります

## 4. モジュールを作る

デザイナのデータソースに FileMaker の表が、DB のテーブルと同じように並びます。テーブルからモジュールを作るのと同じ手順で作れます。

| モジュールの設定 | FileMaker では |
|---|---|
| DataSourceName | FileMaker のデータソース名 |
| DbTable | 表の名前 (OData に公開されるテーブルオカレンス名) そのまま |
| フィールドの DbColumn | フィールド名そのまま (日本語・空白を含む名前もそのまま) |
| Id フィールド | DbColumn は主キーのフィールド。主キーの無い表は `ROWID` |

名前に `.` を含む表と、名前に `"` を含む表・フィールドは扱えません (デザイナに出てきません)。

### 主キーと Id

モジュールの Id は、表の主キー (OData の `$metadata` の Key) の値そのままです。顧客コードや UUID のような値を、そのまま Id として使えます。

- 主キーは FileMaker が決めます。公開されている仕様では、一意・空欄不可などの入力値の制限を付けたフィールドが主キーになり、条件に合うフィールドが無い表は `ROWID` (FileMaker のレコード ID) になります
- 主キーを FileMaker が自動入力する (シリアル番号・UUID) 表は、Id を手入力にしません。作ったレコードの主キーが Id になります
- 主キーを人が決める表 (顧客コードなど) は、Id フィールドを手入力 (`IsManualInput`) にして、詳細の画面で入力させます
- `ROWID` は読み取り専用で、ファイルの移行などで変わることがあります。ほかの表から指す先には使わないでください
- 主キーが複数のフィールドの表は、読むだけです (作成・更新・削除はエラーになります)

### フィールドの型

| FileMaker のフィールド | 列の型 | フィールド |
|---|---|---|
| テキスト | 文字列 | TextField |
| 数字 | 数値 | NumberField。はい/いいえを 1 / 0 で持つ数字は BooleanField |
| 日付 | 日付 | DateField |
| 時刻 | 時刻 | TimeField |
| タイムスタンプ | 日時 | DateTimeField (SaveAsUtc はオフのまま) |
| オブジェクト | 文字列 (中身は読まない) | FileMakerContainerField (下の「オブジェクトフィールド」) |

- FileMaker に真偽の型はありません。BooleanField を数字のフィールドに結ぶと、1 / 0 で保存します
- **タイムスタンプは時差を持たない値として読み書きします。** FileMaker に入っている日時を、そのまま (UTC への変換をせずに) 画面に出し、画面の日時をそのまま保存します。
  DateTimeField の SaveAsUtc はオンにしないでください (ずれます)
- FileMaker から読んだ値は、型ごとに決まった書式 (日付 `yyyy-MM-dd`・時刻 `HH:mm:ss`・タイムスタンプ `yyyy-MM-ddTHH:mm:ss`。時刻とタイムスタンプは小数秒つきも読み、小数秒は落とさずに保ちます) だけを受け付けます。読めない値があると、表・フィールド・値の入ったエラーになります
- 日付のフィールドを日時の値と比べる条件 (スクリプトで書いた検索など) は、日付をその日の 0:00 として比べます (他のデータベースと同じです。時刻のある日時とは等しくなりません。
  「等しくない」の条件は、日付が空欄のレコードを返しません)
- FileMaker で「空欄不可」のフィールドも、列としては空を許す形で見えます。必須かどうかは保存のときに FileMaker が確かめ、足りなければ保存がエラーになります。
  画面で先に止めたいときは、フィールドを必須にしてください
- 使うフィールドだけをフィールドにしてください。フィールドにしていないフィールドは読みも書きもしません

### オブジェクトフィールド

オブジェクトフィールド (ファイル・画像) は、専用のフィールド **FileMakerContainerField** (ツールボックスの「FileMaker のオブジェクト」) で扱います。
FileField・ImageField には結べません。フィールド 1 つがオブジェクトフィールド 1 つで、次のことができます。

- 保存されているファイルのダウンロード
- ファイルを選んで差し替える (保存で FileMaker に書き込みます)・選んだものを取り消す
- 消す印を付けて保存すると、オブジェクトフィールドを空にします (印は外せます)

| プロパティ | 内容 |
|---|---|
| DbColumn | オブジェクトフィールドの列 |
| ファイルの上限 (MB) | 選べるファイルの大きさの上限 (既定 10)。画面で確かめるだけです |

動き:

- **一覧・詳細では中身を読みません。** ファイルがあるかどうかも読まないので、詳細の画面にはファイル名でなく「ダウンロード」のリンクが出ます (ファイルが無いときは、押すと見つからない応答になります)。
  一覧の行には何も出ません。ファイル名を一覧に出したいときは、FileMaker に計算フィールド `GetContainerAttribute ( オブジェクトフィールド ; "filename" )` (結果はテキスト) を作り、TextField で出してください
- 差し替えたファイルは、ほかのフィールドと同じ 1 回の書き込みで、名前と種類と一緒に FileMaker に送ります
- 検索・並べ替え・集計の条件には使えません (使うとエラーになります)。スクリプトから値は読めません
- レコードのコピーでは写しません
- 必須にすると、ファイルが無いと分かっているとき (新しいレコードで選んでいない・消す印を付けた) だけ保存を止めます
- 空のファイル (0 バイト) は選べません (入力エラーになります)
- ファイル名の `"` と `\` は `_` に置き換わって保存されます。`/` があると、最後の `/` より後ろだけが名前になります (`a/b.txt` は `b.txt`。どれも FileMaker の仕様です)。
  ほかの文字 (日本語・空白・`'`・`%`・`+`・`&`・`#` など) はそのまま保存されます
- 読み取りの権限が無いモジュール (書くだけの画面) では、保存した後も選んだファイルが「未保存」の表示のまま残ります。ファイルは保存されていて、もう一度送られることはありません

組み込み (アプリ):

1. クライアント (Blazor) のプロジェクトに `Codeer.LowCode.Blazor.Connectors.FileMaker` を追加し、クライアントとサーバーの起動時に `FileMakerFieldsInitializer.Initialize()` を呼びます (デザインを読む前。デザイナは `.Designer` の `Initialize` が呼びます)
2. ダウンロードの口をアプリに置きます。パスは `FileMakerContainerFieldDesign.DownloadUrl` (クエリ `module`・`id`・`field` の GET)。中で `FileMakerContainers.GetContainerAsync` を呼びます (1 つ目の引数は、上で FileMaker のコネクターを渡した `DbAccessor`)。
   これが、現在の利用者がそのレコードのそのフィールドを読めるか (モジュール・行・フィールドの権限、論理削除) を本体の通常の読み出しで確かめてから、FileMaker から中身を読みます。
   読めない・ファイルが無い・対象が違うときは null を返します

```csharp
[Authorize]
[HttpGet(FileMakerContainerFieldDesign.DownloadUrl)]
public async Task<IActionResult> DownloadAsync(string? module, string? id, string? field)
{
    var file = await FileMakerContainers.GetContainerAsync(_dataService.DbAccess, _dataService.ModuleDataIO, _dataService.Design.DesignData, module, id, field);
    if (file == null) return NotFound();
    Response.Headers.XContentTypeOptions = "nosniff";
    return File(file.Content, "application/octet-stream", SafeFileName(file.FileName));   //名前からパスの区切り・制御文字を外す
}
```

見本は [Source/Example/LowCodeApp.Server/Controllers/FileMakerContainersController.cs](../Source/Example/LowCodeApp.Server/Controllers/FileMakerContainersController.cs) にあります。
ファイル名は FileMaker が返す保存時の名前、返らなければ「フィールド名 + 種類の拡張子」です。
上限 (MB) は画面で確かめるだけで、サーバーは大きさを確かめません。大きいファイルを受けるときは、アプリ・リバースプロキシ・FileMaker Server の要求の大きさの上限も合わせてください。

### 値一覧

メタ情報の更新のときに、FileMaker の値一覧も取り込みます (FileMaker が値一覧を公開している版とアカウントのとき)。

- 取り込むもの: 値一覧の名前と、値・表示 (2 つ目のフィールドの値を表示に使う値一覧なら表示も) の並び。フィールドに値一覧が付いていれば、フィールドの定義に値一覧の名前を書きます
- 値一覧を読めないとき (値一覧を公開していない版・アカウントに権限が無い) は、値一覧なしでメタ情報を更新します (失敗にはしません)。値一覧のうち 1 つが読めないときは、その値一覧だけを除きます。
  ファイルを開けないとき (FileMaker のエラー `802`) は値一覧が無いのとは違うので、メタ情報の更新を失敗にします (前のファイルが残ります)
- 画面では、値一覧を CLB の Enum の定義に写し、フィールドを Enum の選択 (SelectField) にします。保存するのは値、画面に出るのは表示です。
  値一覧の中身を画面のたびに FileMaker から読むことはしません。FileMaker で値一覧を変えたら、メタ情報を更新して Enum の定義を直してください
- 値一覧の名前と、フィールドに付いた値一覧の名前は FileMaker が返したまま書きます (名前どうしを推し量って結ぶことはしません)

### 計算フィールド

計算・集計・グローバルフィールドと、FileMaker が読み取り専用と公開しているフィールドは、読み取り専用の列として見えます (メタ情報のファイルの `"ReadOnly": true`)。
主キーの無い表の `ROWID` も読み取り専用です。

- レイアウトで表示専用 (IsViewOnly) にして置きます。値は FileMaker が計算した結果で、保存のあとで読み直すと出ます
- 新規で空のときは送りません。値を入れて保存するとエラーになります
- 自動入力 (シリアル番号・作成日時など) のフィールドと修正日時のフィールドは、読み取り専用にはなりません。値を入れて上書きできるかは、FileMaker のフィールドの設定 (「入力時に値の変更を禁止」など) で決まります

### ほかの表との関係

- ほかの表を指すフィールド (外部キー) は、相手の表のモジュールを作って LinkField / SelectField で結びます。一覧・詳細で相手の項目 (会社名など) を表示できます
- 親子 (受注と明細など) は DB の親子と同じ作りです。子のモジュールに親を指す LinkField を置き、親のモジュールに子の一覧 (ListField) を置いて、子の LinkField = 親の Id で絞ります。
  親と子を 1 つの画面で作成・編集できます
- 結べるのは同じ FileMaker のデータソースの表同士です。FileMaker の表と DB のテーブルは結合できません

例は Example の `Order` (受注。顧客へのリンクと明細の一覧) と `OrderLine` (明細) です。

### 論理削除・楽観ロック

DB のモジュールと同じ設定で使えます。

- 論理削除: 削除済みを 1 で持つ数字のフィールドに、`LogicalDelete` の BooleanField を結びます。新規のレコードではこのフィールドは空のままで、空は削除されていないものとして扱います
- 楽観ロック: 版を持つ数字のフィールドに、`OptimisticLocking` のフィールド (版を上げる設定) を結びます。新規のレコードでは版は空のままで、最初の更新から入ります。
  動きは下の「保存」を読んでください

## 動き

### 一覧・検索

モジュールの検索条件・並び・ページング・件数は、OData の問い合わせ (`$filter` / `$orderby` / `$top` / `$skip` / `$count`) になって FileMaker で実行されます。

使える検索条件:

- 比較 (等しい・等しくない・大小・範囲)・部分一致・空欄かどうか・候補のどれか (In)
- 条件の組み合わせ (かつ・または・否定)
- LinkField の値での検索 (例: 受注を顧客で絞る)
- LinkField 越しの項目での検索 (例: 受注を顧客の会社名で絞る。リンク先のリンクの項目も)
- 子の一覧の項目での検索 (例: 明細に数量 10 を超える行がある受注・明細にある商品をすべて含む受注・否定も)
- LinkField 越しの項目での並べ替え

LinkField 越しの項目 (顧客の会社名など) の表示は、主表を読んだあと相手の表を主キーでまとめて読み、コネクターが突き合わせます。

LinkField 越しの項目・子の一覧の項目での検索は、コネクターが先に相手の表 (顧客・明細) を条件で読んで主キー (または親の主キー) を集め、
主表を「集めた値のどれかに一致」で読みます。条件の「かつ・または・否定」の意味は DB と同じです (相手のレコードが無い行は、否定を付けても当たりません。
「空欄」の条件だけは、相手のレコードが無い行も空欄として当たります)。

- 相手の表で集めた値・候補のどれか (In) の値は、1 回の問い合わせの URL に収まるだけ入れます (下の「1 回の問い合わせの長さ」)。収まらないときは、収まる条件だけを問い合わせに書いて読み、
  残りの条件はコネクターが読んだレコードで判定します (値の多い条件は URL に収まる分ずつに分けて読みます)。コネクターが重なりを除いて並べ、ページを切ります。分けて読むときも件数は同じ数になります
- 相手の表で当たったレコード・コネクターが判定するために読んだレコードが `MaxRows` を超えたときは、黙って切らずにエラーにします。相手の表で当たる件数が多い条件は、ほかの条件と組み合わせて絞ってください
- LinkField 越しの項目での並べ替えは、条件に合うレコードを全部読み (`MaxRows` まで)、相手の項目を突き合わせてからコネクターが並べてページを切ります。
  件数の多い一覧で使うときは、ほかの条件で絞ってください
- コネクターが並べるとき (LinkField 越しの項目での並べ替え・問い合わせを分けたとき)、空欄は昇順で先・降順で後、文字は文字コードの順です。
  FileMaker が並べる順 (索引の言語) とは違うことがあります

- ページをまたいでも順序が変わらないよう、並びの最後に主キーが足されます
- 件数を絞らない読み出しは、FileMaker が返す続きのページを最後までたどり、`MaxRows` を超えたらエラーにします。一覧には表示件数を設定してください
- 続きのページの URL が、`Host` と違うサーバー、または `Database` のファイルの外を指しているときは、たどらずにエラーにします (パスワードをほかの宛先へ送らないため)
- 文字の比較・部分一致・並びの結果は、FileMaker のフィールドの索引の言語 (照合順序) によって DB と違うことがあります

#### 1 回の問い合わせの長さ

FileMaker Server は、URL (パスと問い合わせ) が長すぎる問い合わせを受け付けません (FileMaker Server 26.0.3 (Linux) では 8,176 バイトまで。日本語は 1 文字 9 バイトほどになります)。
コネクターは、問い合わせごとに URL のバイト数を見積もり、8,000 バイトに収まるように問い合わせを分けます。

- 短い値の候補 (In) は、100 個を超えても URL に収まれば 1 回の問い合わせで読みます (ページ・件数・集計も FileMaker が行います)。収まらないときは分けて読みます (上記)
- 一覧に出す項目 (読むフィールド) の名前も URL に入ります。日本語の長い名前のフィールドが多いと、条件に使える長さがその分短くなり、分けて読む回数が増えます
- 分けられないもの (1 つの値が長すぎる完全一致など) が URL に収まらないときは、`InvalidRequest` のエラーになります。メッセージは
  「The condition has a value that is too long, or the request has too many fields.」です。条件の値を短くするか、一覧に出す項目を減らしてください
- リバースプロキシを挟んだ構成・Windows 版の FileMaker Server では上限が違うことがあります

### 集計

集計 (件数・重複なしの件数・合計・平均・最小・最大を項目ごとにまとめる機能) は、FileMaker の OData の集計 (`$apply`) で FileMaker が計算します
(FileMaker Server 22.0.1 以降の機能です)。条件・集計後の絞り込み・並び・上位の件数も使えます。

- 件数は主キーの値の種類の数で数えます (主キーは重ならず空でないので、レコードの数と同じです)
- LinkField 越しの項目 (顧客の会社名など) でまとめるとき・最小・最大を出すときは、FileMaker で主表のリンクの値ごとに集計してから、コネクターが相手の項目でまとめ直します
- 次の集計は、条件に合うレコードを読んでコネクターが集計します (`MaxRows` まで。超えたらエラー):
  LinkField 越しの項目でまとめるときの平均・重複なしの件数、LinkField 越しの項目の合計・平均・重複なしの件数、主キーが複数のフィールドの表、
  LinkField 越しの項目・子の一覧の項目の条件で集めた値・候補 (In) の値が 1 回の問い合わせの URL に収まらないとき
- 別の集計の結果でレコードを選ぶ集計 (クロス集計で売上の上位 5 社だけを出し、合計もその 5 社の分にするとき) は、選ぶための集計を先に行って選ばれた項目の値の組を集め、
  本体の集計をその項目でも細かく分けて FileMaker で集計してから、選ばれた組だけをコネクターがまとめ直します。
  平均・重複なしの件数はまとめ直せないので、条件に合うレコードを読んで集計します (`MaxRows` まで)
- 日付・日時の項目を期間 (年・四半期・月・週・日・時) でまとめる集計は、FileMaker で日付 (日時) の値ごとに集計してから、コネクターが期間にまとめ直します
  (FileMaker の OData の集計に日付を期間に丸める計算が無いためです)。期間の区切り (週は月曜始まり・年度の開始月) は他のデータベースと同じです。
  件数・合計・最小・最大でも、FileMaker から返る行は「日付 (日時) の値の種類 × ほかの軸の値」の組の数なので、これが `MaxRows` (既定 10000) を超えるとエラーになります。
  タイムスタンプのフィールドは値の種類がほぼレコードの数になります。レコードの多い表では、条件で期間やレコードを絞ってください。
  平均・重複なしの件数はまとめ直せないので、条件に合うレコードを読んで集計します (`MaxRows` まで)

### スクリプトの実行

ExecuteSqlField を「ストアドプロシージャ」にすると、FileMaker のスクリプトを実行します (SQL 文は実行できません)。ボタン (SubmitButtonField) から動かせます。

| ExecuteSqlField の設定 | FileMaker では |
|---|---|
| 種類 | ストアドプロシージャ |
| SQL (テキスト) | スクリプト名 |
| 入力のパラメータ | スクリプトの引数。無ければ引数なし、1 つならその値、2 つ以上なら `{"パラメータ名": 値, ...}` の JSON |
| 出力・戻り値のパラメータ | スクリプトの結果 (Exit Script の値) |

- 要求は `POST {db}/Script.{スクリプト名}` です。HTTP の成否とスクリプトの結果を別に見ます。スクリプトが 0 以外のコードで終わったときは、コードと結果の入ったエラーにします
- 引数の値は、パラメータに結んだフィールドの値のまま送ります (文字は文字・数値は数値・真偽は 1 / 0・日付は `yyyy-MM-dd`・時刻は `HH:mm:ss`・日時は `yyyy-MM-ddTHH:mm:ssZ` の文字。パラメータの型の設定は使いません)
- スクリプトは連携用のアカウントの権限で動きます
- 実行は 1 回だけ送ります (やり直しません)。応答を受け取れなかったときは `WriteResultUnknown` のエラーです。FileMaker 側で結果を確かめてください
- 表を持たない実行用のモジュール (入力のフィールドと結果のフィールド・ボタンだけ) に置くと、ボタンでスクリプトだけが動きます。見本は Example の `OrderCountScript` です
- スクリプトは保存のロールバックで戻りません。レコードの保存と一緒に動かす設定 (保存の前・後) では、スクリプトが失敗しても FileMaker に書き込み済みのレコードは残ります (下の「保存」)

## FileMaker のアカウントでのログイン

アプリの利用者が、FileMaker のアカウントとパスワードでアプリにログインできるようにする部品です。コネクターはアカウントを確かめるだけで、ログインの画面・Cookie の発行・利用者の表との突き合わせはアプリ (ホスト) が行います。

```csharp
var connection = FileMakerConnection.FromDataSources(SystemConfig.Instance.DataSources).First(e => e.Settings.Name == "FileMaker");
var result = await connection.VerifyAccountAsync(accountName, password, "CLBIdentity");   //スクリプトを使わないなら第 3 引数は null
switch (result.Status)
{
    case FileMakerAccountStatus.Succeeded:          //result.AccountName (と result.PrivilegeSetName) で利用者の行を引いてログインさせる
    case FileMakerAccountStatus.InvalidCredentials: //アカウントかパスワードが違う
    case FileMakerAccountStatus.Failed:             //確かめられなかった (FileMaker に届かない・スクリプトの失敗など)。result.Message はログ用
}
```

- 利用者のアカウントで、ファイルの URL (`{db}`) へ `GET` を 1 回送ります (やり直しません)。401 / 403 ならアカウントかパスワードが違うとします
- アカウントを返すスクリプトの名前を渡すと、続けて同じアカウントでそのスクリプトを実行し、結果の JSON `{"accountName": "...", "privilegeSetName": "..."}` をアカウント名と権限セットにします。
  スクリプトの例: `Exit Script [ Text Result: JSONSetElement ( "{}" ; [ "accountName" ; Get ( AccountName ) ; JSONString ] ; [ "privilegeSetName" ; Get ( AccountPrivilegeSetName ) ; JSONString ] ) ]`。
  渡さなければ、入力されたアカウント名をそのまま返します (FileMaker のアカウント名の大文字・小文字の扱いに合わせたいときはスクリプトを使います)
- パスワードはどこにも保存しません (結果・メッセージ・例外・ログに入りません)。連携用のアカウントの接続には触りません
- 失敗しても例外を投げずに結果で返します
- **ログインのあとのデータの読み書きは連携用のアカウントのままです。** 利用者本人の FileMaker の権限では読み書きしません。利用者ごとの権限は、モジュールの権限設定で決めます
- アカウント名・パスワードの総当たりへの対策 (失敗が続いたらロックする) はアプリが行います。Example は ID / パスワードのログインと同じロックの設定を使います

組み込みの見本は Example の `AccountController.LoginFileMaker` (`/api/account/login_filemaker`) と `login.html` です ([Example.md](Example.md))。
確かめた FileMaker のアカウント名を、利用者の表の外部ログイン名 (無ければログイン名) の列と突き合わせます。表に無いアカウントはログインできません。

### 保存

| 操作 | FileMaker への要求 |
|---|---|
| 新規 | レコードの作成。FileMaker が返したレコードの主キーが Id になる |
| 更新 | 主キーを指定して、変更したフィールドだけを更新する。空にしたフィールドは空欄にする |
| 削除 | レコードの削除 (論理削除のモジュールでは、論理削除のフィールドの更新) |

- 新規では、空のフィールドを送りません (FileMaker の自動入力が効きます)
- 新規の応答に主キーが入っていないとき (主キーの無い表の `ROWID` など) は、FileMaker が返した作成済みのレコードの場所を読み直して主キーを得ます。
  読み直せないときは、レコードは作られているかもしれないので、やり直さずに `WriteResultUnknown` のエラーにします
- FileMaker は、無いレコードを主キー指定で更新すると新しいレコードを作ることがあると報告されています。コネクターはこれを止める指定を付けて更新を送り、
  更新しようとしたレコードが無いとき (ほかの人が削除したときなど) は新しいレコードを作らずにエラーにします。それでも FileMaker がレコードを作ったと応答したときは、そのことが分かるエラーにします
  (この動きは実物の FileMaker Server ではまだ確かめていません)
- FileMaker の入力値の制限・自動入力・スクリプトトリガは FileMaker 側で動きます。保存が止められたときは、FileMaker のメッセージのエラーになります
- **FileMaker への保存はレコード 1 件ごとに確定します。ロールバックはしません。** 同じ保存の中のほかの処理が失敗しても戻りません。
  親と明細を一緒に保存する画面や、FileMaker と DB を一緒に書く画面は、途中まで保存された状態が起こりえます
  (保存がデータソースごとに確定するのは、DB のデータソースを 2 つ使うときと同じです)。そろっていないと困る組み合わせは、画面を分けてください
- 一括の追加も 1 件ずつ作ります。保存が途中で失敗したとき、FileMaker に書き込み済みのレコードは残ります。どのレコードが残ったかは保存の結果 (`ModuleSubmitResult.UnrevertedRecords`) に入るので、
  アプリ (ホスト) がそれを利用者に伝えます (見本は Example の `ExceptionHandlerUtils`)。照合してから続きを保存してください
- **楽観ロック・論理削除の条件が付いた更新は、FileMaker の条件つきの更新 1 回で書きます。** 版などの条件が付いた更新と論理削除 (削除の印を書く更新) は、
  「このキーで、版がこの値で、削除済みでないレコード」を条件にして FileMaker に一度に送り、FileMaker が返す「更新したレコードの数」で書けたかを知ります。
  条件の確認と書き込みが FileMaker の 1 回の処理の中なので、確かめてから書くまでの間に別の更新が入ることはありません。0 件なら、ほかの人が先に更新した (または削除された) ものとして保存は失敗します。
  更新したレコードの数が応答から読めなかったときは、書けたかどうかが分からないので `WriteResultUnknown` のエラーにします (下の項目と同じ)
- 書き込みを送ったあと応答を受け取れなかった場合 (通信の失敗・タイムアウト・FileMaker Server 側の失敗・想定外の応答) は、実行されたかどうかが分かりません。
  コネクターはやり直さず (二重に作らないため)、`WriteResultUnknown` のエラーにします。FileMaker 側で結果を確かめてください
  FileMaker Server につながる前に失敗したとき (名前を解決できない・接続を拒まれた・TLS でつながらない・プロキシを通れない) は、何も送られていないので `ServiceUnavailable` のエラーです (下の「エラー」)。
  ただし削除は、つながる前の失敗でも `WriteResultUnknown` です。削除の要求には本文が無く、本文の無い要求は送ったあと応答なしで切られると .NET が自動で送り直すことがあり、その送り直しでつながらなかったときも同じ形の失敗になるため、送られていないと言い切れません
  (作成・更新・スクリプトの実行は本文を付けて送るので、送り直されません。引数なしのスクリプトの実行も長さ 0 の本文を付けて送ります)

## エラー

コネクターの失敗は `FileMakerException` で、`Kind` で種類が分かります。`ErrorCode` に FileMaker のエラーコード (FileMaker が返した文字のまま。`-1023` のような負の値もあります)、`StatusCode` に HTTP のステータスが入ります。パスワードや接続文字列はメッセージに入りません。

| Kind | 内容 |
|---|---|
| `NotSupported` | 設定の誤り・コネクターが扱えない操作 (下の「使えないもの」) |
| `Authentication` | 認証の失敗・アクセス権が無い (アカウント・パスワード・`fmodata` の拡張アクセス権) |
| `NotFound` | ファイル・表・レコードが無い。ファイルを開けない (FileMaker のエラー `802`。ファイルが閉じている・無い) も `NotFound` で、メタ情報の更新・ファイルのダウンロードでは「無い」として読み飛ばさずにエラーにします |
| `InvalidRequest` | 入力・FileMaker の検証のエラー (必須・一意・型・計算フィールドへの書き込みなど)、`MaxRows` の超過、リダイレクトが返った (`Host` の設定を確かめる。要求は処理されていない)、問い合わせの URL が長すぎる (条件の値が長すぎる・項目が多すぎる。上の「1 回の問い合わせの長さ」) |
| `ServiceUnavailable` | FileMaker Server 側・通信の障害。サーバーの証明書を信頼できずに TLS でつながらないときもこれです (自己署名の証明書で `CertificateThumbprint` が無い・拇印が違う。上の「自己署名の証明書のとき」。TLS のバージョンが合わない・相手が TLS でないときも同じ形で、どれも何も送らずに 1 回で失敗します。原因は `InnerException` に入ります。削除だけは `WriteResultUnknown` です (上の「保存」)) |
| `ServiceUnavailable` (つながらず何も送られなかった) | FileMaker Server につながらなかった (名前を解決できない・接続を拒まれた・プロキシを通れない)。要求はまだ送られていないので、書き込み (作成・更新・スクリプトの実行) でも `WriteResultUnknown` にはしません (削除は、上の「保存」のとおり `WriteResultUnknown`。TLS でつながらないときも同じです)。メッセージは `Could not connect to FileMaker Server, so nothing was sent.` で、原因は `InnerException` に入ります |
| `WriteResultUnknown` | 書き込みを送ったが、実行されたかどうかが分からない |
| `Unknown` | 上のどれにも当たらない応答 (JSON でない応答・決まった書式で読めない値など) |

読み出しは一時的な失敗 (混雑・障害・通信の失敗) を時間を置いて 3 回までやり直します。書き込みはやり直しません。

## 制限

### FileMaker の仕様によるもの

- オブジェクトフィールド (ファイル・画像) の中身は、一覧の要求では読めません (レコードごとに別の要求で読みます)。そのため一覧・詳細では中身もファイルがあるかも読みません (上の「オブジェクトフィールド」)
- FileMaker のタイムスタンプは時差を持たないため、日時を UTC として保存することはできません
- 名前に `.` を含む表、名前に `"` を含む表・フィールドは扱えません
- 集計は FileMaker Server 22.0.1 以降で使えます
- 連携用のアカウントに見せていない表・フィールドは、メタ情報に出ないので使えません (アクセス権セットで見えるものだけです)
- FileMaker のレコードの修正回数 (`ROWMODID`) は、楽観ロックの版に使えません (FileMaker がフィールドとして公開しないため、メタ情報に出ません)。版には数字のフィールドを作ってください (上の「論理削除・楽観ロック」)
- 入力値の制限の「空欄不可」のフィールドを更新で空にすると、FileMaker のエラーは `8309` ("Incompatible types in assignment") です (作成のときは `509`)。メッセージから「空欄不可」とは読み取れません
- パスワードが空の FileMaker のアカウントでは、FileMaker のアカウントでのログインはできません (コネクターが送らずに失敗にします)
- 値一覧を取り込めるのは、FileMaker が値一覧を OData で公開している版とアカウントのときだけです
- スクリプトは FileMaker Server で動かせるスクリプトステップだけが動きます (画面・ダイアログを出すものは使えません)

### コネクターがまだ対応していないもの

今後の版で対応を検討しているものです。

- 繰り返しフィールドの 2 つ目以降の値
- FileMaker のレイアウト・ポータル
- 利用者本人の FileMaker の権限での接続、FileMaker Cloud (Claris ID)・OAuth での接続・ログイン

### いまの作りによるもの

- 保存はレコード 1 件ごとに確定し、ロールバックしません (上の「保存」)
- FileMaker が返す URL (続きのページ・作成したレコードの場所) は、`Host` と同じサーバーの `Database` のファイルの下を指すときだけ使います
- 主キーが複数のフィールドの表は読むだけです
- ExecuteSqlField・QueryField などの SQL を直接書く機能は使えません (ExecuteSqlField はスクリプトの実行だけ。上の「スクリプトの実行」)。
  SQL 文の ExecuteSqlField を置いたモジュールは保存できず、退避つきの削除 (削除したレコードを別の表へ移す設定) も使えません
- オブジェクトフィールドを FileField・ImageField に結べません (専用のフィールド FileMakerContainerField で扱います)。CLB のファイルのフィールドは、ファイルの中身をレコードの外の保存先に置き、レコードにはファイルの番号と名前を持つ作りで、
  保存先はどのレコードのファイルかを知りません (FileMaker のレコードの中のオブジェクトフィールドを保存先にできません)
- オブジェクトフィールドのファイル名は、読み直さない保存の直後のほかは画面に出ません (一覧・詳細でファイルがあるかを読まないため)。名前は計算フィールドで出してください
- 値一覧はメタ情報の更新のときに取り込むだけです。画面の候補は Enum の定義から出します
- スクリプトの実行と FileMaker のアカウントでのログインの確認は、やり直しません (通信が切れたら失敗として返します)
- 表の定義はメタ情報のファイルから読みます。FileMaker で表・フィールドを変えたら、メタ情報を更新してデザインをデプロイし直してください
- 列どうしの比較・JSON の列のノードでの検索・意味検索のようなフィールド独自の検索条件は使えません
- LinkField 越しの項目・子の一覧の項目での検索で相手の表に当たる件数、LinkField 越しの項目での並べ替えで読むレコードの件数、LinkField の表示で相手の表から読むレコードの件数、コネクターが集計するときに読むレコードの件数は `MaxRows` までです (上の「一覧・検索」「集計」)
- コネクターが並べるとき・問い合わせを分けたときの空欄・文字の扱いは、FileMaker の並び・比較と違うことがあります (上の「一覧・検索」)
- LinkField 越しの項目・子の一覧の項目での検索、集計、値一覧の取り込み、スクリプトの実行、FileMaker のアカウントでのログインは、実物の FileMaker Server ではまだ確かめていません (モックで確かめています)
