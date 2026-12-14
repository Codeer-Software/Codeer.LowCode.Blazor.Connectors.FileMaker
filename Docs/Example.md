# サンプルアプリ (Source/Example) を手元で動かす

`Source/Example` は、コネクターを組み込んだ Web アプリ (Cookie 認証のテンプレート) とデザイナ、そのデザインのプロジェクトです。
FileMaker のモックにつないで、顧客・商品・受注 (明細つき)・担当者・操作ログの一覧・検索・詳細・保存と、
明細の項目での検索・集計・値一覧・スクリプトの実行・FileMaker のアカウントでのログインを試せます。

| フォルダ | 内容 |
|---|---|
| `LowCodeApp.Server` / `LowCodeApp.Client` / `LowCodeApp.Client.Shared` | Web アプリ。コネクターの組み込みは `LowCodeApp.Server/Infrastructure/DataService.cs` (`DbAccessor` の `Connectors` に `FileMakerConnector` を渡す所) |
| `LowCodeApp.Designer` | コネクターを組み込んだデザイナ |
| `Design` | デザインのプロジェクト (`app.clprj`)。モジュール `Customer` / `Product` / `Order` / `OrderLine` / `Staff` / `AuditLog` (FileMaker)、`OrderByProduct` / `SalesByCustomer` / `OrderCountScript` (見本の画面) と `AppUser` (ログインするユーザー・SQLite) |
| `Data/main.sql` | ログインするユーザーの表と、最初のユーザー (admin / admin)・FileMaker のアカウントでログインするユーザー (山田 太郎) |

.NET 10 の SDK が要ります (デザイナとモックは .NET 8)。Elaphos のライセンスを登録したマシンで動かします。
以下のパスは例です。変えるときは、それぞれの設定を同じ値にそろえます。

## 1. モックを起動する

```
dotnet run --project Source/FileMaker.Mock
```

`http://localhost:5082` で待ち受けます。接続文字列は次のとおりで、このあと 2 か所で使います。

```
Provider=FileMaker;Host=http://localhost:5082;Database=Sales;User=mock_user;Password=mock-password
```

モックを止めるとデータは最初に戻ります。モックの使い方は [FileMakerMock.md](FileMakerMock.md) にあります。

## 2. デザイナの設定を作る

`Source/Example/Design/designer.settings.Development.json` を作ります (リポジトリには入れません)。

```json
{
  "ConnectionStrings": {
    "Main": "Data Source=C:/Codeer.LowCode.Blazor.Local/Data/filemaker_example.db;",
    "FileMaker": "Provider=FileMaker;Host=http://localhost:5082;Database=Sales;User=mock_user;Password=mock-password"
  },
  "CurrentDeployInfoName": "local",
  "DeployInfo": {
    "local": {
      "DeployMethod": "FileSystem",
      "AppName": "App",
      "Directory": "C:\\Codeer.LowCode.Blazor.Local\\Designs\\FileMaker"
    }
  }
}
```

表の定義と値一覧は `Design/ServerFiles/filemaker.FileMaker.metadata.json` (モックの定義から作ったもの) から読みます。デザイナもアプリも FileMaker (モック) には取りに行きません。
モックのデータのファイルを変えたときは、デザイナで Tools > FileMaker のメタ情報を更新 を実行し、デザインをデプロイし直します (アプリは配られたデザインに入ったこのファイルを読みます)。

## 3. ログインするユーザーの DB を作る

`C:\Codeer.LowCode.Blazor.Local\Data` のフォルダを作ってから、デザイナをビルドして (WPF なので VS の MSBuild)、`sql` コマンドで `Data/main.sql` を流します。
前の版の `main.sql` で DB を作ってあるときも、流し直します (表を作り直し、FileMaker のアカウントでログインするユーザーが入ります)。

```
LowCodeApp.Designer.exe sql Source/Example/Design --datasource Main --file Source/Example/Data/main.sql --out sql-result.json
```

## 4. デザインを送る

デザイナで `Source/Example/Design/app.clprj` を開き、デプロイします。`C:\Codeer.LowCode.Blazor.Local\Designs\FileMaker\App.zip` ができます。
メタ情報のファイル (`ServerFiles/`) もこの中に入り、アプリはここから表の定義を読みます。前の版のサンプルでデプロイした App.zip にはこのファイルが無いので、デプロイし直してください。

## 5. アプリを起動する

FileMaker の接続文字列は `appsettings` に書かず、環境変数で渡します (PowerShell の例)。

```
$env:ConnectionStrings__FileMaker = "Provider=FileMaker;Host=http://localhost:5082;Database=Sales;User=mock_user;Password=mock-password"
dotnet run --project Source/Example/LowCodeApp.Server --launch-profile http
```

`http://localhost:5085` を開き、admin / admin でログインします。メニューの「顧客」から一覧・検索・詳細・保存を試せます。保存はモックのデータに入ります。

### FileMaker のアカウントでログインする

ログインの画面で「FileMaker のアカウントでログイン」にチェックを付け、モックのアカウント `taro.yamada@example.com` / `taro-password` (架空のもの) でログインします。ホームに「ログイン中: 山田 太郎」と出ます。

- アプリ (`AccountController.LoginFileMaker`) は、FileMaker (モック) にそのアカウントで入れるかを確かめ、スクリプト `CLBIdentity` が返すアカウント名で `AppUser` の外部ログイン名の列を引いてログインさせます
- `AppUser` に行が無いアカウント (モックの `hanako.sato@example.com`) と、パスワードの違うアカウントはログインできません
- ログインのあとのデータの読み書きは、接続文字列のアカウント (`mock_user`) のままです
- 設定は `appsettings.json` の `FileMakerLogin` (`DataSourceName` = 確かめる FileMaker のデータソース、`IdentityScript` = アカウント名を返すスクリプト。空なら入力したアカウント名で引く)。`DataSourceName` を空にすると、チェックボックスは出ません
- 失敗が続いたアカウント名は、ID / パスワードのログインと同じ設定 (`LoginLockout`) でロックします

| モジュール | 内容 |
|---|---|
| `Customer` (メニューの「顧客」) | FileMaker の `Customers`。主キーは人が決める顧客コード (Id を手入力)。日本語・空白を含むフィールド名、有効フラグ (1 / 0) |
| `Product` (「商品」) | `Products`。主キーは商品コード (Id を手入力)。詳細の「カタログ」はオブジェクトフィールドのフィールド (`P-100` にだけファイルがある)。ダウンロード・ファイルを選んで保存・消す印を付けて保存を試せます |
| `Order` (「受注」) | `Orders`。顧客へのリンク (会社名を表示)・計算フィールドの税込金額 (表示だけ)・楽観ロック (`Version`)・論理削除 (`Deleted`) と、明細の一覧。明細は受注の詳細の中で足す・直す・消すことができます |
| `OrderLine` | 受注の明細 `OrderLines`。受注へのリンクと、商品を候補にした選択。メニューには出しません |
| `Staff` (「担当者」) | `Staff` |
| `AuditLog` (「操作ログ」) | `AuditLog`。主キーの無い表 (Id は `ROWID`)。読み取り専用 |
| `OrderByProduct` (「商品から受注を探す」) | 商品を選ぶと、その商品を明細に含む受注を出す (受注の一覧の条件 `Lines.Product.Value` = 選んだ商品。明細の項目での検索) |
| `SalesByCustomer` (「顧客別の売上」) | 明細の数量を 顧客 × 商品の分類 で集計するクロス集計 (スクリプトの `ModuleAggregator`)。数量の多い 5 社だけを出し、合計もその 5 社の分 |
| `OrderCountScript` (「受注件数 (スクリプト)」) | 顧客を選んでボタンを押すと、FileMaker のスクリプト `CountOrders` を実行して受注の件数を出す (ExecuteSqlField のストアドプロシージャ) |

そのほかの見本:

- 受注の一覧に顧客の会社名 (リンク越しの項目 `Customer.CompanyName`) を出し、会社名で検索・並べ替えます (並びはページフレームの受注のリンクの設定)
- オブジェクトフィールドのダウンロードの口は `LowCodeApp.Server/Controllers/FileMakerContainersController.cs` (中で `FileMakerContainers.GetContainerAsync`)。
  フィールドの型は `LowCodeApp.Client.Shared` が参照する `Codeer.LowCode.Blazor.Connectors.FileMaker` にあり、`AppInfoService` (クライアント) と `Program.cs` (サーバー) で `FileMakerFieldsInitializer.Initialize()` を呼びます。
  一覧・詳細ではファイルがあるかを読まないので、詳細には「ダウンロード」のリンクが出ます (ファイルが無ければ見つからない応答)
- 顧客の「状態」は、FileMaker の値一覧 `顧客ステータス` を写した Enum (`Design/Enums/顧客ステータス.enum.json`) の選択です。画面には表示 (取引中など)、FileMaker には値 (Active など) が入ります

DB とデザインの置き場所は `LowCodeApp.Server/appsettings.Development.json` (`ConnectionStrings:Main`・`DesignFileDirectory`) です。環境変数 `ConnectionStrings__Main`・`DesignFileDirectory` でも上書きできます。

## 実物の FileMaker Server につなぐ

モックの代わりに実物の FileMaker Server につなぐときの手順です。実物のファイルには、モックと同じ名前の表 (`Customers` / `Products` / `Orders` / `OrderLines` / `Staff` / `AuditLog`)・値一覧 `顧客ステータス` / `商品分類`・スクリプト `CountOrders` / `CLBIdentity` と、`fmodata` の拡張アクセス権を持つ連携用のアカウントを用意しておきます。

1. **デザインのプロジェクトを写す**: `Source/Example/Design` をリポジトリの外のフォルダ (例 `C:\Codeer.LowCode.Blazor.Local\FileMakerLive\Design`) に写し、以下はその写しで行います
   (リポジトリのメタ情報のファイルはモックの定義なので、書き換えない)
2. **デザイナの設定**: 写しの `designer.settings.Development.json` に、`Main` の DB・デプロイ先を上の「2. デザイナの設定を作る」と同じ形で書きます (別の DB ファイル・別のデプロイ先にしておくと、モック用と混ざりません)
3. **メタ情報を実物から更新する**: デザイナで写しの `app.clprj` を開き、Tools > FileMaker のメタ情報を更新 を実行します。このときデザイナの `FileMaker` の接続文字列は実物のものにします
   (パスワードを書いたファイルは、終わったら消すか、リポジトリに入らない場所に置く)。`ServerFiles/filemaker.FileMaker.metadata.json` が実物の定義と値一覧に置き換わります。
   このメニューの中身は `FileMakerMetadataFile.UpdateAsync(接続, プロジェクトのフォルダ)` なので、デザイナの設定にパスワードを書きたくなければ、環境変数の接続文字列で `FileMakerConnection.FromDataSources` から接続を作ってこれを呼ぶ小さなプログラムでも更新できます
4. **ログインするユーザーの DB とデプロイ**: 上の「3.」「4.」と同じ手順を写しに対して行います (デザイナを開かずにデプロイするなら `LowCodeApp.Designer.exe deploy <写しのフォルダ>`。デプロイ先の設定に `"AllowCliDeploy": true` が要ります)
5. **アプリを起動する**: 接続文字列を実物にして、DB とデザインの置き場所を写しのものにします (PowerShell の例)。

```
$env:ConnectionStrings__FileMaker = "Provider=FileMaker;Host=https://fms.example.local;Database=Sales;User=clb_api;Password=<パスワード>;CertificateThumbprint=<拇印>"
$env:ConnectionStrings__Main = "Data Source=C:/Codeer.LowCode.Blazor.Local/FileMakerLive/Data/filemaker_live.db;"
$env:DesignFileDirectory = "C:/Codeer.LowCode.Blazor.Local/FileMakerLive/Designs"
dotnet run --project Source/Example/LowCodeApp.Server --launch-profile http
```

FileMaker Server が既定の自己署名の証明書のままなら、`CertificateThumbprint` にその証明書の拇印を書きます (正式な証明書なら要りません。調べ方は [FileMaker.md](FileMaker.md) の「自己署名の証明書のとき」)。
拇印が無い・違うと、画面の読み書きも FileMaker のアカウントでのログインもつながりません (ログインは「ログインに失敗しました」)。

モックとの違い (サンプルのデザインはモックのデータを前提にしています):

- 実物のファイルに行が無ければ、一覧は空から始まります (モックにだけある `P-100` のファイルなどはありません)。顧客・商品・受注を画面から作って試します
- 一意の列が 2 つある表 (例 `Staff` の社員コードとメール) は、FileMaker が複合キーで公開するので読み取り専用になります。画面に「新規作成」「保存」「削除」は出ますが、
  保存・削除は「A table with a composite key cannot be written through a FileMaker data source (table 'Staff').」のエラーになります
- 自動入力 (シリアル番号・UUID) のキーの列は、実物では読み取り専用の列になることがあります (受注番号・明細のキーは FileMaker が採番します)
