# Codeer.LowCode.Blazor.Connectors.FileMaker - Project Guide

引き継ぎの入口は `Docs/Handover.md` (人が読む現在地・準備・次にやること)。

## プロジェクト概要

Codeer.LowCode.Blazor (CLB) のモジュールを Claris FileMaker (FileMaker Server がホストするファイル) のテーブルに結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.FileMaker.Server` / `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` (MIT) として配布する。

- **ターゲット**: .NET 8.0 / C# (Nullable 有効, ImplicitUsings 有効)
- **本体**: NuGet パッケージ `Codeer.LowCode.Blazor` で参照する (ビルドとテストはパッケージだけでできる)。
  本体のソース (社内のリポジトリ `Codeer.LowCode.Blazor`。公開していない) は参照用で、直接編集しない。
  コネクターの約束 (条件の形・空の値・日時・並び・書き込み) は、マニュアルの「データソースのコネクターを作る」
  (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) にある
- **作りの手本**: `Codeer.LowCode.Blazor.Connectors.NetSuite` (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite 。手元に無ければこのリポの隣に clone して読む。同じ構成の先行コネクター。プロジェクトの分け方・csproj・テストのハーネス・Example・Designer の結線はここに揃える)。
  兄弟の `Codeer.LowCode.Blazor.Connectors.Pleasanter` (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Pleasanter) とも同じ形。
  結合・集計をメモリで行う部品などは各リポが写しで持つ (共通化は先送りと決めてある)。接続の失敗の扱いなど 3 本に共通する不具合は、3 本をそろえて直す (0.1.1 はそうした)
- **現在地と次にやること**: `Docs/Handover.md` と `Docs/TODO.md`
- **利用者向けドキュメント**: `Docs/FileMaker.md` / モックは `Docs/FileMakerMock.md` / サンプルは `Docs/Example.md`
- **TODO**: `Docs/TODO.md` (これから対応する予定のもの。TODO はこのファイルに置いて Git で管理する)
- **調査資料**: `Docs/01_filemaker_api_inventory.md` (API 調査) / `Docs/02_filemaker_connector_spec.md` (仕様案。外部の調査者の提案で、このリポの決定ではない) /
  `Docs/03_filemaker_admin_api_matrix.md` (Admin API) / `Docs/04_research_request.md` (追加調査の依頼) /
  `Docs/05_filemaker_odata_research_results.md` (04 への回答。公式資料・公開された応答・第三者の検証による。実機の測定は 0 件)

## リポジトリ構成

```
Source/
├── Codeer.LowCode.Blazor.Connectors.FileMaker.slnx
├── Codeer.LowCode.Blazor.Connectors.FileMaker.Server/   # サーバー側ライブラリ (WPF・ASP.NET に依存しない)
│   ├── FileMakerConnector.cs           # 本体の IDataSourceConnector / IDataSourceProcedureConnector の実装 (公開の入口)。表の定義・読み出し・集計・書き込み・スクリプトの実行 (CallProcedureAsync)
│   ├── FileMakerConnection.cs          # 接続 1 つ: 認証・送信 (再試行・エラー分類)・定義・OData の読み書き・値一覧の読み出し・スクリプトの実行 (RunScriptAsync)・利用者のアカウントの確認 (VerifyAccountAsync)
│   ├── FileMakerAccountResult.cs       # VerifyAccountAsync の結果 (Succeeded / InvalidCredentials / Failed)
│   ├── FileMakerConnectionSettings.cs  # ConnectionString "Provider=FileMaker;..." の読み取り
│   ├── FileMakerTableDefinition.cs     # OData の $metadata (EDMX) → 表と列の定義
│   ├── FileMakerMetadataFile.cs        # 定義と値一覧を保存したファイル (デザインのサーバー専用ファイル。デザイナ = FromProject / アプリ = FromDeployedDesign・UpdateAsync で更新)
│   ├── ODataBuilder.cs                 # 本体の部品 (ConnectorSelectQuery / ConnectorAggregateQuery / 条件) → 読み出し・集計の計画
│   ├── OData.cs                        # 計画と条件の構文木 (FilterNode)・$filter の書き出し・リテラル・名前の囲み
│   ├── ODataExecutor.cs                # 読み出し・集計の計画の実行 (値を集める条件の読み替え・要求の分割・メモリでの並び・$apply)
│   ├── FileMakerContainers.cs          # オブジェクトフィールドの列の値 (JSON) の読み解きと、書き込みの本文 (Base64 + 注釈)・ダウンロード (GetContainerAsync)
│   ├── FileMakerContainerFile.cs       # GetContainerAsync の結果 (FileName・Content)
│   └── FileMakerException.cs
├── Codeer.LowCode.Blazor.Connectors.FileMaker/          # クライアント用パッケージ (Razor クラスライブラリ・net8)。FileMakerContainerField (Design / Data / ランタイム / Component)・FileMakerFieldsInitializer
├── Codeer.LowCode.Blazor.Connectors.FileMaker.Designer/ # デザイナ用 (WPF)。SpecDocs の登録・メタ情報の更新メニュー・デザイナ用の IDbAccessor
│   ├── FileMakerDesignerInitializer.cs # Initialize(env) = SpecDocs の登録・FileMakerFieldsInitializer.Initialize() (ツールボックスに出す) / Setup(env) = Tools のメニュー (メタ情報の更新) とデザインチェックの案内 (FileMaker のデータソースを使うモジュールがあり、そのデータソースの表が 1 つも読めない = メタ情報のファイルが無いとき、データソースごとに 1 件「メタ情報がありません。Tools > FileMaker のメタ情報を更新 を実行」。位置なしの AppSettingsDesignCheckInfo) / CreateConnectors (DbAccessor の Connectors に渡すコネクター。定義はプロジェクトのサーバー専用ファイルから読む)
│                                       # 接続文字列が誤っているデータソースは CreateConnectors が飛ばし (開いても落ちない)、使っていればデザインチェックに「接続文字列に誤りがあります: <検証の文言>」を 1 件 (メタ情報の案内は出さない)。メタ情報の更新は MessageWindow のエラー
│   └── SpecDocs/FileMaker.md           # AI が FileMaker のモジュールを設計するための仕様 (デザイン側のことだけを書く)
├── FileMaker.Mock/                                      # FileMaker の OData API のモック (ASP.NET Core・SQLite のインメモリ)。パッケージにしない
├── Codeer.LowCode.Blazor.Connectors.FileMaker.Test/     # NUnit。HTTP の偽物 (Harness/FakeFileMaker) の単体テストと、モック (TestServer) + 本体の ModuleDataIO の結合テスト (Mock*Test・Harness/MockHarness)
├── Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest/   # NUnit の GUI テスト。Example のデザイナを起動して Friendly で操作する (NetSuite の DesignerTest と同じ作り)
│   ├── Harness/MockServer.cs          # モックを Kestrel で 127.0.0.1 の空きポートに立てる (要求を数える・止めて立て直す)
│   ├── Harness/DesignProject.cs       # テストごとの一時フォルダ: Example/Design の写し (手元の designer.settings.Development.json と .ide は写さない) と Main の SQLite (Example/Data/main.sql)
│   ├── Harness/DesignerSteps.cs       # メタ情報の更新のメニューを押して成功のトーストを待つ・期待値のファイルを FileMakerMetadataFile.UpdateAsync で直接作る
│   ├── Drivers/DesignerDriver.cs      # 起動 (引数で app.clprj を開く)・メニュー・トースト・MessageWindow・表の定義・表からモジュール作成・デザインチェック (API の直呼びと、メニューと同じ入口で出力の一覧に出して行をダブルクリック)
│   ├── FileMakerDesignerTest.cs       # モック相手
│   └── LiveFileMakerDesignerTest.cs   # 実物相手 ([Explicit]・Category Live)
└── Example/                                             # サンプル (パッケージにしない)。動かし方は Docs/Example.md
    ├── LowCodeApp.Designer/         # コネクターを組み込んだデザイナ (WPF・net8)。結線の見本 (App.xaml.cs / DbAccessorFactory.cs)。Design の AppUser のため Extras.Designer も組み込む
    ├── LowCodeApp.Server/ LowCodeApp.Client/ LowCodeApp.Client.Shared/   # Web アプリ (net10)。NetSuite の Example (Starter の Cookie ホストを書き出したもの) と同じ
    │                                # テンプレートとの違い: DataService.cs の DbAccessor の Connectors に FileMakerConnector を渡す結線 (定義は FileMakerMetadataFile.FromDeployedDesign)・.Server の ProjectReference・appsettings (Main = SQLite / FileMaker / FileMakerLogin)・パッケージの版 (公開済みの版)
    │                                # FileMaker のアカウントでのログイン: AccountController.LoginFileMaker (/api/account/login_filemaker)・Infrastructure/FileMakerLoginSettings.cs・SystemConfig.FileMakerLogin・
    │                                #   login_options の FileMaker・Client の wwwroot/login.html と login.js (チェックボックス「FileMaker のアカウントでログイン」)
    │                                # FileMaker の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__FileMaker)
    │                                # オブジェクトフィールド: Controllers/FileMakerContainersController.cs (ダウンロード。FileMakerContainers.GetContainerAsync に DataService.DbAccess を渡す)・Client.Shared の ProjectReference と AppInfoService / Server の Program.cs の FileMakerFieldsInitializer.Initialize()
    ├── Design/                      # デザインのプロジェクト。Customer (状態 = 値一覧の Enum) / Product (カタログ = オブジェクトフィールドのフィールド) / Order (顧客リンク・リンク越しの会社名での検索と並び・計算フィールド・楽観ロック・論理削除・明細の一覧) / OrderLine / Staff / AuditLog (ROWID・読み取り専用) (FileMaker)・
    │                                # OrderByProduct (明細の項目での検索) / SalesByCustomer (集計 = ModuleAggregator + Extras のクロス集計。上位 5 社 = WithinGroupsOf) / OrderCountScript (スクリプトの実行)・
    │                                # Enums/顧客ステータス.enum.json (値一覧を写したもの)・AppUser (SQLite)・ServerFiles/filemaker.FileMaker.metadata.json (モックの定義と値一覧)
    └── Data/main.sql                # ログインするユーザーの表と admin / admin・FileMaker のアカウントでログインするユーザー (taro・外部ログイン名 = モックのアカウント taro.yamada@example.com)
```

パッケージは 3 つ: サーバーは `.Server`、デザイナは `.Designer` (`.Server` と無印に依存)、クライアントのフィールドは無印 (`Codeer.LowCode.Blazor.Connectors.FileMaker`。core だけに依存)。
`.Server` は無印を参照しない (フィールドの型は名前の文字で見分ける。`FileMakerContainers.ContainerFieldDesignTypeFullName`)。無印はスコープ付き CSS を使わず、ホストに DI 登録を求めない。

## ビルド・テスト

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.FileMaker.Server -m:1
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1
```

テストは `FileMaker.Mock` も参照してビルドする (結合テストはモックの `mock-data.json` を使い、テストごとにモックを作り直す)。結合テストだけ流すなら `--filter "FullyQualifiedName~Mock"`。

`.Designer` と `Example/LowCodeApp.Designer` は WPF なので dotnet CLI ではなく VS の MSBuild でビルドする
(`"C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" <csproj> -restore -m:1 -v:m -p:UseSharedCompilation=false`。
パスの `Professional` は入れた VS のエディションに読み替える (Community / Enterprise)。以下のコマンドも同じ)。

参照するパッケージは nuget.org から取る (`NuGet.config` は置いていない)。Example の Web アプリは net10 なので .NET 10 SDK も要る。

### GUI テスト (DesignerTest)

`DesignerTest` も WPF なので VS の MSBuild でビルドする (ビルドすると Example のデザイナも先にビルドされる)。テストの実行は別コマンドで `dotnet test` (出力の dll を渡す)。

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 "C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest/Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.csproj -restore -m:1 -v:m -p:UseSharedCompilation=false
dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.dll
# 実物 (拇印は実行時に環境変数で渡す。パスワードはユーザー環境変数 CLB_FILEMAKER_TEST_PASSWORD)
CLB_FILEMAKER_TEST_THUMBPRINT=<拇印> dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.dll --filter "TestCategory=Live"
```

- 実行するとデザイナの画面が実際に立ち上がる (テストごとに起動して閉じる)。操作中はマウス・キーボードに触らない。CLB のライセンスを登録したマシンで動かす
- デザインはテストごとに `Example/Design` を一時フォルダ (`%TEMP%/FileMakerDesignerTest/<guid>/Design`) に写して開く (リポジトリの `Example/Design` は書き換えない)。写しの `designer.settings.Development.json` (Main = 一時フォルダの SQLite・FileMaker の接続文字列) はテストが書き、終わりにフォルダごと消す
- 1 回の起動に上限 (120 秒) があり、超えるとそのテストが起動したデザイナだけを止める。待ちは全部タイムアウト付き (既定 30 秒・FileMaker に届かないときのエラーは 60 秒)
- WebView (Blazor) の中は WPF のラッパーで触れないので、表からのモジュール作成とデザインチェックは対象プロセスの中の API を直接呼ぶ (NetSuite と同じ)
- モック相手 (8 件): 開く (FileMaker のモジュールを開けてデザインチェック 0 件 = メタ情報の更新の案内も出ない・開くだけでは要求を送らない)・メタ情報の更新 (ファイルを消して / 中身を変えておいて、同じモックから `FileMakerMetadataFile.UpdateAsync` で直接作ったファイルと同じ内容になる・値一覧も入る)・
  更新の後の表の列 (型) と表からのモジュール作成・モックを止めた / 誤ったパスワード (モックのもの) の更新 (MessageWindow のエラー・ファイルが変わらない)・メタ情報のファイルが無いときの表示 (デザインチェックが本体の「表が無い」6 件 + メタ情報の更新の案内 1 件・出力の一覧で案内の行の位置の欄は空で、ダブルクリックすると全体設定のタブが開きエラーにならない・Tools のメニューで更新すると 0 件に戻る)・接続文字列が誤り (Host なし) → 開ける・デザインチェックに「接続文字列に誤りがあります」1 件 (案内は出ない)・その行のダブルクリックと更新のメニューでも落ちない (更新は MessageWindow のエラー)
- 実物相手 (`LiveFileMakerDesignerTest`・`[Explicit]`・読むだけ): 接続先は `Live*Test` と同じ環境変数 (`CLB_FILEMAKER_TEST_PASSWORD` 必須・`CLB_FILEMAKER_TEST_THUMBPRINT` は接続文字列の `CertificateThumbprint`・HOST / DATABASE / USER は既定あり)。
  デザイナは接続文字列を設定のファイルからしか読まないので、一時フォルダの写しの `designer.settings.Development.json` にだけ書き、テストの終わりに (失敗しても) 消す。誤ったパスワードは送らない

## 設計: 本体のコネクター (IDataSourceConnector) として載せる (OData API)

本体の `IDataSourceConnector` と、名前で呼ぶ処理の口 `IDataSourceProcedureConnector` (`Codeer.LowCode.Blazor.DataIO.Connectors`) を実装する (`FileMakerConnector`)。ホストは DbAccess パッケージの `DbAccessor` の `Connectors` に渡す (このリポのライブラリは DbAccess を参照しない)。
本体がモジュールの読み書きを表と列の言葉の部品 (結合・exists・権限と論理削除の条件を合成済み) にして渡すので、コネクターは部品を OData に訳すだけ (SQL は届かない)。 (NetSuite 版と同じ形)

```
ModuleDataIO (認可・インターセプタ・一覧/保存の組み立て = 本体のまま)
  └─ ModuleDataIOForDb が、データソースがコネクターなら部品 (ConnectorSelectQuery など) を組む
       └─ IDbAccessor.GetConnector (DbAccessor の Connectors)
            ├─ FileMaker のデータソース → FileMakerConnector → ODataBuilder → ODataExecutor → FileMakerConnection (OData API)
            └─ それ以外 (コネクターなし) → DbAccessor の SQL
```

- 結線: `new DbAccessor(dataSources) { Connectors = FileMakerConnection.FromDataSources(dataSources).Select(e => new FileMakerConnector(e, metadataFile)).ToArray() }` (アプリ = Example の `DataService`・デザイナ = Example の `DbAccessorFactory` が `FileMakerDesignerInitializer.CreateConnectors(dataSources)` を渡す)
- FileMaker のデータソースへの SQL は `DbAccessor` が断る。表の定義と ExecuteSql のストアドプロシージャ (`CallProcedureAsync`) は本体がコネクターを見て呼ぶ (下の「スクリプトの実行」)
- 本体が断るもの (コネクターに届かない): QueryField のモジュール・SQL 文の ExecuteSqlField (あるモジュールの書き込みは書く前に断る)・退避つきの削除・JSON のノードの条件と並び・フィールドが作る SQL の条件 (`FieldSqlMatchCondition`)・コネクターをまたぐ exists

### なぜ Data API ではなく OData API か (2026-11-16 決定)

調査資料 (`Docs/02`) は Data API (レイアウト単位) を標準に勧めているが、通常のモジュールの土台は OData API にした。理由:

- コネクターに届くのは本体が組んだ表と列の言葉の部品。OData は表 (テーブルオカレンス) 単位で、条件 (`$filter` の入れ子の and / or / not・比較・部分一致)・並び・ページ・件数が部品とほぼ 1 対 1 に写る。
  Data API の検索は「同じ要求の中は AND・要求どうしは OR・除外は別要求」で、入れ子の条件を正確に表せず、文字の一致も単語単位・索引の言語しだいで本体の条件と意味がずれる
- モジュールの Id に表の主キー (業務キー・UUID) をそのまま使える。Data API の Id は内部の recordId で、既存の外部キー (顧客コードなど) が CLB のリンクにならない・ファイルの移行で変わる
- 要求ごとの Basic 認証で、15 分で切れるセッションとセッション数の上限を管理しなくてよい
- Claris 自身が OData を「外部のツールから表として読み書きする」用途に置いている (BI ツール・Excel)

Data API でしか出来ないもの (レイアウトのポータル・レイアウトに付いた値一覧・modId つきの更新・利用者本人のセッション) は、必要になったときに個別の機能として足す。

### 設定

データソース (本体の DataSources) に書く。`DataSourceType` は `Connector` (SQL のデータソースではない種別)。FileMaker かどうかは接続文字列の `Provider` で見分ける。

```
Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=clb_api;Password=...
```

| キー | 内容 |
|---|---|
| `Provider` | `FileMaker` 固定 (これがあるデータソースだけを FileMaker として扱う) |
| `Host` | FileMaker Server の URL (`https://` 必須。`http://` は `localhost` / `127.0.0.1` だけ許す = モック用) |
| `Database` | ファイル名 (拡張子なし) |
| `User` / `Password` | `fmodata` の拡張アクセス権を持つファイルアカウント (Basic 認証) |
| `MaxRows` | ページングなしの読み出しで読む行数の上限 (既定 10000。超えたら黙って切らずにエラー) |
| `TimeoutSeconds` | 1 要求のタイムアウト (既定 100)。`int.MaxValue / 1000` (2147483) を超えると `Validate` で `FileMakerException` (HttpClient.Timeout の上限) |
| `CertificateThumbprint` | 信頼するサーバー証明書の拇印 (SHA-256 = 64 桁 / SHA-1 = 40 桁の 16 進。`:` と空白は無視・大文字小文字を区別しない)。空 (既定) なら OS の検証だけ。下の「接続」の「証明書」 |

`Records` に当たる「対象の表の列挙」は置かない。データソース = そのファイルが OData で公開する全部の表 (`$metadata` 1 回で全部取れる)。絞るなら FileMaker のアカウントのアクセス権で絞る。

### 名前の対応

- 表名 (モジュールの DbTable) = OData の EntitySet 名 (テーブルオカレンス名) そのまま
- EntitySet の型は `EntityType` 属性 (名前空間つき。`com.filemaker.odata.<ファイル>.fmp12.<表>_` の形) で引く。型の名前は表名と一致しない (実物は表名に `_` を付けた名前) ので、名前の一致では探さない。名前空間 (か Alias) で引けない型は外す
- 列名 (DbColumn) = フィールド名そのまま (日本語・空白を含む名前もそのまま)
- 名前に `.` を含む表は扱わない (本体が `スキーマ.表` と読む)。名前に `"` を含む表・列も扱わない。定義から外す
- モジュールの Id = `$metadata` の `<Key>` の列 (主キー)。`<Key>` の無い表 (実物の公開 XML では 13 型中 6 型) は `ROWID` 列 (数値・読み取り専用) を定義の先頭に足してキーにする。
  `ROWID` / `ROWMODID` は実物の `$metadata` の Property に並ばない。型の `BestRowID` 注釈は `<Key>` のある表にも付くが、`<Key>` を上書きしない。複合キーの表は書き込み不可 (読むだけ)
- 行の URL のキー (`FileMakerTableDefinition.KeyLiteral`。書き込みとオブジェクトフィールドのダウンロードの 1 か所): 文字 `T('x')`・数字 `T(1)`。`<Key>` の無い表は ROWID が主キーなので `T(n)` (公式「主キーが無ければ ROWID」)。
  `<Key>` があるのに使えず ROWID にした表 (主キーがオブジェクトフィールド・列にできない列) は `T(ROWID=n)` (`T(n)` は FileMaker の主キーの値と読まれる。C23)。この印は定義の `RowIdByName` (メタ情報のファイルにも `"RowIdByName": true`。付く表だけ書く)

### 型

| OData ($metadata) | 列の .NET の型 | 備考 |
|---|---|---|
| `Edm.String` | string | |
| `Edm.Decimal` / `Edm.Double` / `Edm.Int32` / `Edm.Int64` など数値 | decimal | FileMaker の数字フィールド。真偽の列は無い (BooleanField は数字の列に 1 / 0) |
| `Edm.Date` | DateOnly | `yyyy-MM-dd` |
| `Edm.TimeOfDay` | TimeOnly | `HH:mm:ss` |
| `Edm.DateTimeOffset` | DateTime | FileMaker のタイムスタンプは時差を持たない。書くときは壁時計の値に `Z` を付け、読むときは時差の部分を捨てて壁時計の値にする (UTC 変換しない) |
| `Edm.Binary` / `Edm.Stream` (オブジェクトフィールド) | string (`RawDbTypeName` = `filemaker_container`) | 値は JSON の文字。下の「オブジェクトフィールド」 |

- 読んだ値は決まった書式だけ受け付ける (数字 = JSON の数値か不変カルチャの数値の文字・日付 `yyyy-MM-dd`・時刻 `HH:mm:ss[.小数秒]`・タイムスタンプ `yyyy-MM-ddTHH:mm:ss[.小数秒][Z|±hh:mm]`。小数秒は保つ。null と `""` は null)。読めない値は表・列・値を入れた `FileMakerException`
- 必須でも列の定義は null 可で見せる (必須は FileMaker が保存時に確かめる)
- 読み取り専用の列: 定義の `IsReadOnly`。判定は `FileMakerTableDefinition.IsReadOnly` の 1 か所。対象は `ROWID` / `ROWMODID` と、注釈
  `com.filemaker.odata.Calculation` / `Summary` / `Global` (`Bool="true"` か Bool 属性なし)・`Org.OData.Core.V1.Computed`・`Org.OData.Core.V1.Permissions` が Read だけ
  (属性の形 `EnumMember="..."` と子要素 `<EnumMember>` の両方) の列。`AutoGenerated` (自動入力)・`VersionID` (修正日時) は読み取り専用にしない (自動入力の値を上書きできるかはファイルの設定しだい)。
  作成で値があればエラー、更新の対象に入っていたらエラー (本体は変わった項目だけを送る)
- 作成の本文に値が null の列は入れない (読み取り専用かどうかに関わらず)。FileMaker の自動入力 (シリアル・UUID・作成日時など) を null で潰さないため

### 部品の読み替え (ODataBuilder)

本体が渡す部品を `ODataBuilder` が計画 (`ODataRead` / `ODataAggregate`) にし、`ODataExecutor` が実行する。受け付けない形は `FileMakerException` (`NotSupported`) で拒否する (条件を落として続けない)。
別名は主表が `""` (`ODataBuilder.MainAlias`)、結合が `"j" + JoinId`。無い結合の番号・重なった番号・定義に無い列は例外。

| 本体の口 | FileMaker (OData) |
|---|---|
| `SelectAsync(ConnectorSelectQuery)` (列・結合・Where・並び・Limit / Offset) | `GET {db}/{t}?$select=...&$filter=...&$orderby=...&$top=N&$skip=M`。行は `Columns` の順の値の配列で返す。`$select` は結果の列と結合の元の列 (`ROWID` も列として来れば書く) |
| `IncludeTotalCount` | `GET {db}/{t}/$count?$filter=...` (`text/plain` の数字。`Accept` は `*/*` = 実物は `Accept: text/plain` を 400 / `406` で断る)。条件に合う行を全部読んだとき (要求を分けた・メモリで並べた・Limit なし) は読んだ行を数える |
| `AggregateAsync(ConnectorAggregateQuery)` (軸・集計値・Having・並び・Limit・WithinGroupsOf) | `GET {db}/{t}?[$filter=...&]$apply=groupby((列,...),aggregate(...))` (条件は `$filter`。下記「集計」) |
| `InsertAsync(ConnectorInsertCommand)` | `POST {db}/{t}` (`Prefer: return=representation`)。`KeyColumnNames` はキーの列 1 つ (違えば例外・複合キーの表は書けない)。キーは応答の本文から読む。本文が無い (204)・本文にキーが無い (`ROWID` は既定の応答に入らない) ときは `Location` (無ければ `OData-EntityId`) の URL を `$select=<キー>` で GET して読む。読めなければ `WriteResultUnknown` (POST は再送しない) |
| `UpdateAsync(ConnectorUpdateCommand)` (Key・Values・ExpectedVersion・Where) | 条件 (`ExpectedVersion`・`Where`) なし: `PATCH {db}/{t}(<キー>)` + `If-Match: *` (無いキーへの PATCH で FileMaker が行を作らないように。無ければ 404 / `-1023` → `IsUpdated` = false)。それでも 201 が返ったら「行が作られた」と分かるエラー。<br>条件あり: `PATCH {db}/{t}?$filter=(キー eq K) and (版 eq V) and (...)` 1 回 (`If-Match` なし)。変わった行の数は応答のヘッダー `fmodata.affected_rows` (0 → `IsUpdated` = false・無い / 数字でない → `WriteResultUnknown`)。下記。`Key` はキーの列 1 つ (違えば例外) |
| `DeleteAsync(ConnectorDeleteCommand)` (Key) | `DELETE {db}/{t}(<キー>)` (`If-Match` は付けない。無い行は何もしない) |

一括の追加の口は無い (本体が 1 行ずつ `InsertAsync` を呼ぶ)。保存が途中で失敗したとき、FileMaker に書き込み済みの行は本体が `ModuleSubmitResult.UnrevertedRecords` に載せる (利用者向けの文言はホスト。Example の `ExceptionHandlerUtils`)。

条件 (`ConnectorCondition`) は構文木 (`FilterNode`) に読んで `$filter` にする。本体は否定を葉まで押し下げ、定数を畳み、値の null を葉で決めてから渡す (木は単調・比較と In の値に null は来ない):

| 部品 | $filter |
|---|---|
| `ConnectorCompareCondition` (Equal / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual) | `a eq v` / `lt` / `le` / `gt` / `ge` |
| `ConnectorCompareCondition` (NotEqual) | `(a ne null) and (a ne v)` (空の行は合わない = 本体の約束。FileMaker の `ne` が空の行を返すかに頼らない) |
| `ConnectorIsNullCondition` (`IsNot`) | `a eq null` / `a ne null` |
| `ConnectorContainsCondition` (`IsNot`) | `contains(a,'文字')` / `(a ne null) and (not (contains(a,'文字')))` |
| `ConnectorInCondition` (`IsNot`) | `(a eq v0) or (a eq v1)` / `(a ne null) and (not (...))`。列の種類で書けない値は外す (全部外れたら偽) |
| `ConnectorAndCondition` / `ConnectorOrCondition` | `(x) and (y)` / `(x) or (y)` |
| `ConnectorNoRowsCondition` | 0 行を返す (要求を送らない) |
| 結合先の列 (`ConnectorColumnRef.JoinId` あり。多段も) の比較・空の判定 | 結合先を条件で読んで結合先の列の値を集め、結合元の列の一致にする (下記) |
| `ConnectorExistsCondition` (`IsNot`。一覧をまたぐ条件・`ContainsAll` の複数・リンク先の一覧の入れ子) と中の `ConnectorOuterColumnCondition` | 子の表を条件で読んで子の列の値を集め、親の列の一致にする (下記) |

- 値はリテラルにして埋める: 文字は `'...'` (`'` は `''`)、数値はそのまま、bool は 1 / 0、DateOnly は `yyyy-MM-dd`、TimeOnly は `HH:mm:ss[.小数秒]`、DateTime は `yyyy-MM-ddTHH:mm:ss[.小数秒]Z` (書き込みの値も同じ書式)。最後にクエリ文字列として URL エンコードする
- 列名はいつも `"..."` で囲む (`$select` / `$filter` / `$orderby` / `$apply`。`OData.Name`)。実物 26.0.3 は `Id`・`Count` などを囲まずに書くと予約語と読んで 400 / `-1002` ("Error: parse failure in URL at: 'Id'") で断り、
  どの名前が当たるかは公開されていないので、名前によらず囲む (2026-12-04)。URL のパスの表名は URL エンコードだけ。キーの `ROWID=n` は囲まない
- 書き込みの本文の数値は文字 (`"12.5"`) で送り、`Content-Type: application/json; IEEE754Compatible=true` を付ける (`FileMakerConnection` の書き込み)。
  実物 26.0.3 は JSON の数値の整数でない値を有効数字 6 桁ほどに丸めて保存する (`1234567.5` → `1234570`)。`IEEE754Compatible=true` のときだけ文字の数を受け付け、桁を落とさない (無いと 400 / `8309`)。
  応答の数値は JSON の数値で返る (文字で返っても読む)
- 並び: `ConnectorOrder` → `$orderby=c desc,...`。ページングつき (Limit あり) なら最後にキーの列を足す (順序が決まるように)。結合先の列での並びは下記 (メモリで並べる)
- 一覧の封筒は `@odata.context` / `@odata.count` / `@odata.nextLink` と短い `@context` / `@count` / `@nextLink` のどちらも読む (実物の公開応答に短い `@context` がある)。行の中の `@` で始まるキー (`@id` / `@editLink` など) は列にしない
- 数字は JSON の生のトークンから decimal にする (double を経由しない)
- ページングなしの読み出しは nextLink を最後までたどる。`MaxRows` を超えたらエラー
- 結合 (`ConnectorJoin`。LinkField の表示名・多段あり): OData では結合しない。
  主表を読んだあと、結合ごとに結合元の値を集めて `GET {db}/{u}?$filter=(id eq a or id eq b ...)&$select=...` で読み (値は URL に収まる分ずつ = 下記「1 回の要求の URL の長さ」。読む行は合わせて `MaxRows` まで・超えたらエラー)、メモリで突き合わせる。
  親の結合を先に処理する (多段)。結合先に同じ値の行が複数あれば最初の 1 行。結合元が null の行は結合先の列が null。数と文字の結合 (`CompareAsText`) も突き合わせは値の文字なので同じ扱い
- 結果: 列の種類に合わせた .NET の型の値を `Columns` の順に並べた配列。空は null

Id のほかに条件 (楽観ロックの `ExpectedVersion`・論理削除などの `Where`) が付いた更新は、条件つきの PATCH 1 回で書く (`FileMakerConnection.UpdateWhereAsync`: `PATCH {t}?$filter=(キー eq K) and (版 eq V) and (...)`)。
条件の判定と書き込みが FileMaker の 1 回の要求の中なので、確かめてから書くまでの間に別の更新が入らない。変わった行の数は応答のヘッダー `fmodata.affected_rows` で読み、0 なら `IsUpdated` = false。
ヘッダーが無い・数字でない応答は書けたか分からないので `WriteResultUnknown` (送り直さない)。条件が必ず偽 (畳んで偽の定数) なら要求を送らずに false。
実物 26.0.3 で確かめたこと: 合う行が 1 つなら 200 + `fmodata.affected_rows: 1`、無ければ 200 + `0` で行は作られない (無いキーでも)。応答の本文は `{"@context": ..., "value": [...]}` で、更新した行のうち更新後も条件に合う行が入る (版の列を書き換えると、書けても空。読まない)。
ETag は返らず `If-Match` の版は無視される (なので付けない)。`ROWMODID` は `$filter` に書ける。
`ExpectedVersion` の値が null なら「列が空」(`列 eq null`) を条件にする。送る列の無い更新 (本文 `{}`) は書かずに、条件に合う行があるかを `{t}/$count?$filter=...` で数えて返す (実物は本文 `{}` の条件つきの PATCH を 400 にする)。
削除の部品はキーだけ (条件は来ない) なので、条件つきの DELETE は使わない。

#### 別の表を読んで値を集める条件 (結合先の列・一覧をまたぐ条件)

FileMaker の OData で結合先・子の表の列を条件に書く方法は、$expand の中の並びと絞り込みだけで、親を絞る・親を並べるのは確かめられていない (`Docs/05` E39)。
条件の意味を保ったまま、別の表を先に読んで値を集め、主表の一致の条件に置き換える。

- 否定は本体が葉まで押し下げて渡すので、コネクターは葉の `IsNot` を「列が空でない and not 比較」と書くだけ (真・偽を別に持つ木は要らない)
- 結合先の列の条件 (別名 A の列) は、結合ごとに主表まで持ち上げる (`ODataBuilder.Lift`): 結合先を葉の条件で読んで集めた値に結合元が一致。
  結合先が無い行 (結合元が空・相手が無い) はどの比較にも合わない。「空」(`ConnectorIsNullCondition`) だけは結合先が無い行も合う (「値のある結合先」に一致しない行 = `not (一致)`。結合元が空の行も合う)
- exists: 中の `Where` の and の位置にある結び付き (`ConnectorOuterColumnCondition`。子の主表の列 = 1 つ外の主表の列) を 1 つだけ受け付ける。子の表を残りの条件で読んで子の列の値を集め、親の列が一致。`IsNot` は一致しない (親の列が空なら exists は偽 = not exists は真)。
  結び付きが無い・2 つ以上・or の中・等しい以外・結合先を経由するものは拒否
- 集めた値との一致 (`InSetNode` / `ValuesNode`) は真か偽 (unknown にならない): 列が空の行は偽、その `not` は列が空の行も真 (結合先が無い行の「空」・not exists の意味)。
  `$filter` には `not` を「(x eq null) or not ((x eq a) or ...)」と空の行を明示して書く (FileMaker の `not` が空の行を返すかに頼らない)。一致そのものは `(x eq a) or ...` で、空の行は返らない。
  要求の経路 (1 回・分割)・集計の `$apply` の filter・メモリでの評価が同じ意味になる
- 実行 (`ODataExecutor.ResolveAsync`): 値を集める条件 (`InSetNode`) を、集めた値 (`ValuesNode`) にして畳み直し、`not` を集めた値との一致の直前まで押し下げる
  (`PushNotToValues`。ド・モルガン。集めた値を含まない主表の比較の `not` は葉に書いたまま)。集めた値が無ければ偽 (要求を送らない)。
  値は列の種類のリテラルにする (数字の列に文字の値など、書けない値は一致しない)。値を集める読み出しも `MaxRows` まで (超えたらエラー)
- 1 回の要求に入れる値と比較は、URL の長さで決める (下記「1 回の要求の URL の長さ」。値の数では決めない)。収まらなければ (`ReadFilteredAsync`)、and でつながる条件ごとに:
  集めた値を含まない条件 (主表の比較) と、集めた値を含む条件のうち収まるもの (値の少ない順) は要求に書く。残りの条件は読んだ行をメモリで評価し、
  要求にはその条件の一致を「真」に緩めた条件 (主表の比較だけ) を書いて読む行を絞る。残りの条件の中の主表の比較の真偽は「その比較 and 要求の条件」でキーを読んで知る
  (比較ごとに 1 回。FileMaker の比較の意味のまま・メモリで比較を評価しない)。要求に書いた条件に読む行を絞る一致が無ければ、残りの条件のうち値の少ない「一致 (と主表の比較) の or」を 1 つ選び、
  一致の値を組に分けて要求に書く (組ごとに 1 回 + or の中の主表の比較で 1 回。組に分けるのに要る空きは `MinPieceRoom` = 500 バイト。足りなければその条件もメモリで評価する)。
  要求の数は (組の数) × (1 + 残りの条件の中の主表の比較の数) まで (条件の大きさに比例。一致の真・偽で分けて再帰すると、値の多い条件の数だけ要求が倍になるので、その形にはしない)。
  分けた結果はキーで重ねを除き、合わせて `MaxRows` を超えたらエラー (緩めた条件で読む行も `MaxRows` まで)
- 要求を分けた一覧は、条件に合う行を全部読んでメモリで並べてページを切る (`$orderby` / `$top` を付けない)。件数も分けて読んだ行を数える (`$count` と同じ数になる)
- メモリでの値の一致は `KeyText` (値の文字) の完全一致。実物 26.0.3 の `eq` も大文字小文字・全角半角・かなを区別するので同じ意味 (索引の言語を変えたフィールドでは違いうる)

#### 1 回の要求の URL の長さ

実物 26.0.3 (Linux・nginx・HTTP/1.1) は URL のパス + 問い合わせが 8,176 バイトを超えると 414 を返す (FileMaker に届く前に断られる)。値の多い条件・長い値・列の多い `$select` でこれを超えないよう、要求を分けるかを URL のバイト数で決める (2026-12-03。前は値と比較の数 50 で分けていた。日本語の列名の多い `$select` と値の多い条件で 414 になり、短い値の In は 50 個を超えると全部読む経路に落ちていた)。

- 上限は `OData.MaxUrlBytes` = 8,000 (実物の 8,176 に余裕を持たせた値)。`$filter` に使える量は `OData.FilterRoom(表の URL, $filter 以外の問い合わせの長さ)` = 上限 − 表の URL (scheme・host を含む) − `$filter` 以外の問い合わせ − 10。最低 `MinFilterRoom` = 1,000 (`$select` だけで上限に近い要求でも、条件を 1 つずつは送る。そのときは 414 になりうる)
- `$filter` 以外の問い合わせ: 一覧 (`ReadAsync`) は `$select`・`$orderby`・`$top` / `$skip`、分けて読む読み出し (`ReadFilteredAsync`) は `$select` にキーとメモリで評価する条件の列を足した一番長い形 (`OData.SelectLength`)、集計は `$apply`、結合先の読み出し (`FileMakerConnector.ReadJoinAsync`) は `$select`
- 条件の量 (`ODataExecutor.Fits(filter, room)` が見る): 集めた値 1 つは `OData.ValueCost` = "(列 eq 値) or " を URL に符号化したバイト数、比較 1 つは `OData.TermCost` = "(比較) and " のバイト数 (+1)、集めた値の not は列が空の行を明示する部分 `OData.NotValuesCost(列)` を足す。集めた値を含まない条件は分けられないのでそのまま書く (長すぎれば 414 = URL が長すぎるエラー)
- 短い値の In は 100 個を超えても、収まれば今までどおり 1 回の要求 (`$top` / `$skip`・`$count`・`$apply`) で、全部読む経路に落ちない。実物 26.0.3 で 230 個の `(Name eq 'V00001') or ...` (7,800 バイト) が 1 回で通ることを確認済み
- 値を組に分けるとき (`OData.Batches`) も同じ量で区切る。値 1 つで量を超える値はそれだけの組 (URL に入らなければ 414)
- 送る前の確かめ: `FileMakerConnection.CheckOwnUrl` が 60,000 字を超える URL を送らずに `InvalidRequest` にする (`System.Uri` に入らない長さ。条件つきの更新 `UpdateWhereAsync` も通る)。
  414 と 60,000 字超のメッセージは「The condition has a value that is too long, or the request has too many fields.」(利用者が直せること = 長すぎる値・多すぎる項目を伝える)
- 見積もりは `$filter` の正確な長さではない: and / or の入れ子の括弧と区切りは数えない (集めた値を含む条件が and に k 個並ぶと 7k バイトほど少なく見積もる)。上限 8,000 と実物の 8,176 の差・表の URL の scheme と host の分が余裕になる

#### 結合先の列での並び

$expand 先の並びは使わない。条件に合う主表の行を全部読み (`MaxRows` まで。超えたらエラー)、結合してからメモリで並べ、ページを切る。
並びの最後にキーの列 (昇順) を足す。空の値は昇順で先・降順で後、文字は序数で比べる (実物 26.0.3 の `$orderby` も同じ。索引の言語を変えたフィールドでは違いうる)。件数は今までどおり `$count`。

#### 集計 (`$apply`)

本体の `ModuleDataIO.AggregateAsync` が組む部品 (`ConnectorAggregateQuery`) を集計の計画 (`ODataAggregate`) に読み (`ODataBuilder.AggregateAsync`)、`$apply` にする。
公式の集計関数 (22.0.1 以降: sum / min / max / average / countdistinct。`Docs/05` E38) と filter / groupby だけを使う。

- 受け付ける項目: 軸 (`ConnectorAggregateGroup`。列か、日付を期間に丸めた列)・軸の表示名 (`DisplayColumn`。結果の `GroupDisplayValues` に、グループの中の最小の値を返す)・
  集計値 (`ConnectorAggregateMeasure`: Count / CountDistinct / Sum / Average / Min / Max。列なしは Count だけ)・`Having` (集計値の添字と比較)・`Limit`・
  並びの段 (`ConnectorMeasureOrder` / `ConnectorGroupValueOrder` / `ConnectorGroupDisplayOrder` / `ConnectorGroupEmptyLastOrder` / `ConnectorGroupListOrder`。本体が渡した順に当てるだけ)。添字が範囲の外なら例外
- 軸のある集計の結果は `ReadApplyRowsAsync` がページに分けて読む: 軸で `$orderby` し、`$top=10000` と `$skip` で 10,000 組ずつ。実物 26.0.3 は `groupby` の組が 10,000 を超えても
  1 回の応答で 10,000 組だけ返し、続きのリンクを付けない (2026-12-04 確認。分けないと黙って切れる)。合わせて `MaxRows` を超えたらエラー (既定 10000 なので、10,000 組を超える集計は `MaxRows` を上げないとエラー)
- 行数 (Count) は `countdistinct(キーの列)` で数える。キーは重ならず空でないので行数と同じ (実物 26.0.3 で使えることを確認)。`$count` (`aggregate($count as n)`) と `count` は使わない (実物 26.0.3 は 400 / `-1002`)
- 条件は `$apply` の `filter(...)` でなく `$filter` に書く (実物 26.0.3 は `filter(...)` を 400 / `-1002` で断り、`$filter` を集計の前に当てる)
- 結合先の列 (軸・最小・最大) は、主表の結合元の列でも細かく `groupby` してから、結合先を読み (値は URL に収まる分ずつ)、メモリでまとめ直す (件数・合計は足す・最小・最大はその中の最小・最大)。
- まとめ直しが要るときの平均・重複なしの件数 (細かい集計からは出せない)、結合先の列の合計・平均・重複なしの件数 (主表の行ごとに数える)、複合キーの表 (キーの列 1 つで数えられない)、
  1 回の要求に書けない条件は、行を読んでメモリで集計する (`MaxRows` まで。超えたらエラー)
- 集計後の絞り込み・並び・上限はメモリで行う (空の値の位置は本体が並びの段 `ConnectorGroupEmptyLastOrder` で決めて渡す)
- 軸なしの集計は行が無くても 1 行 (件数 0・ほかは null)。軸が空の行は空の軸のグループになる
- 応答: 行の別名のキーをそのまま読み、数値は JSON の数値でも数値の文字でも読む。読めなければ `FileMakerException`。実物 26.0.3 の行の無い `aggregate(...)` は 1 行 (軸ありは 0 行)・集計値に `"別名@type"` の注釈が付く。
  合計・平均の値の形 (数値か文字か・桁) は数字の列が無く確かめていない (E38)
- 日付を期間に丸める軸 (`ConnectorAggregateGroup.Bucket` = 時・日・週・月・四半期・年。丸める前に足す時差 `UtcOffsetMinutes`・年と四半期は年度の開始月 `FiscalYearStartMonth` (1〜12 でなければ例外)。丸める列は日付・日時だけ)。
  FileMaker の OData の集計に日付の関数が無いので、丸める前の列で細かく `groupby` してメモリで丸めてまとめ直す (`ODataExecutor.Truncate`。
  日付は 0:00 の日時として丸め、週は月曜・年と四半期は年度の月だけずらして丸めて戻す)。鍵の型 (時 = 日時・ほか = 日付) は本体が決める。
  平均・重複なしの件数はまとめ直せないので行を読んでメモリで集計する。行を選ぶ定義の突き合わせの列も同じ丸め方で読む。
  件数・合計・最小・最大でも `$apply` の応答の行は「丸める前の日付 (日時) の値 × ほかの細かく分ける列」の組の数で、`ReadApplyAsync` が `MaxRows` まで読む (超えたらエラー)。
  タイムスタンプの列はほぼレコード数になる (利用者向けには `Docs/FileMaker.md`・SpecDocs に書いてある)
- 行を選ぶ定義 (`ConnectorAggregateQuery.WithinGroupsOf`。Extras のクロス集計が、2 つの軸で上位・集計後の絞り込みがあるときに作る):
  選ぶ集計を先に実行して軸の値の組を集め (0 行なら何も選ばない)、本体の集計は突き合わせる列でも細かく分けて集計し、
  組が一致する細かいグループだけをメモリでまとめ直す。細かく分けるので、平均・重複なしの件数は行を読んでメモリで集計する。
  入れ子 (選ぶ集計にさらに行を選ぶ定義)・別の表の集計で選ぶものは拒否

テストは部品を直接渡すもの (`ODataBuilderTest`・`FileMakerConnectorTest`) と、本体の `ModuleDataIO` を実際に通すもの (本体のパッケージを上げたらこのテストで確かめる) の両方。

### 接続 (FileMakerConnection)

- 長生きのオブジェクト (HttpClient・定義を持つ)。`FromDataSources` は設定が同じなら同じ接続を返す。`FileMakerConnector` と `DbAccessor` は要求ごとに作ってよい
- 認証: 要求ごとに `Authorization: Basic` (セッションは無い)
- 証明書 (`CertificateThumbprint`。2026-12-04): 送信の口は `FileMakerConnectionSettings.CreateHandler` の 1 か所 (連携用の接続と `VerifyAccountAsync` の接続の両方)。OS の検証に通る証明書はそのまま通し、通らないときだけ、サーバー証明書の拇印 (桁数で SHA-256 / SHA-1 を選ぶ) が一致すれば信頼する。
  検証を無効にする設定は作らない (連携用のアカウントのパスワードをなりすましに渡しうる。指定した 1 枚だけ信頼する)。理由: 社内 LAN の FileMaker Server は既定の自己署名の証明書のままのことが多く、正式な証明書を前提にすると導入の最初で止まる。
  桁数・文字が正しくなければ `Validate` でエラー。同じ接続かの判定 (`GetIdentityKey`) にも正規化した拇印が入る。拇印の合わない接続は TLS で止まり (`ServiceUnavailable`・InnerException に `AuthenticationException`。削除 (本文の無い書き込み) だけは `WriteResultUnknown` = 下の「再試行」)、HTTP の要求 (パスワード) は送られない。
  テスト: `FileMakerConnectionSettingsTest` (読み取り・正規化・Validate・GetIdentityKey) / `CertificateThumbprintTest` (テストの中で作った自己署名の証明書の https の Kestrel にモックを載せて) / `LiveCertificateTest` (実物)
- リダイレクト (3xx) には従わず `InvalidRequest` にする (書き込みが GET に化ける・本文が別のホストへ送られるため)。書き込みの成功は想定のステータスだけ (作成 201/200/204・更新 200/204・削除 200/204。ほかの 2xx は `WriteResultUnknown`。更新の 201 は行が作られたと分かるエラー)
- サーバーが返した URL (nextLink・作成の Location) は、相対なら要求した URL に対して解決し、同じ scheme / host / port で `{db}` の下にあるときだけ、認証を付けて GET する (組み直さない・二重にエンコードしない)。それ以外の nextLink はエラー、Location は使わない (キーが読めなければ `WriteResultUnknown`)
- 件数 (`/$count`) は `text/plain` の数字として読む。数字でなければ `Unknown`。要求の `Accept` は `*/*` (実物 26.0.3 は `text/plain` を含むと 400 / `406`)
- 問い合わせの URL のカンマは符号化しない (`OData.ToQueryString`)。実物は `$select` / `$orderby` の区切り・関数の引数・`in` の並びの `%2C` を区切りと読まず 400 (`8309` / `-1002`)。文字の値の中は生でも `%2C` でも同じ
- 定義: `FileMakerConnector` に `FileMakerMetadataFile` を渡せばそのファイルから読む (下の「定義のファイル」)。渡さなければ `GET {db}/$metadata` を 1 回読んでプロセスの間持つ
- 再試行: 読み出しは 429 / 502 / 503 / 504 / 通信失敗を 3 回まで。書き込みは再試行しない。書き込みを送ったあとの通信失敗・タイムアウト・5xx は `WriteResultUnknown` (実行されたか分からない)。
  ただしつながる前の失敗 (`HttpRequestException.HttpRequestError` が NameResolutionError / ConnectionError / SecureConnectionError / ProxyTunnelError = `IsNotSent`) は送られていないので、本文のある書き込み (作成・更新・条件つきの更新・スクリプト) でも `ServiceUnavailable` ("Could not connect to FileMaker Server, so nothing was sent.")。TLS の握手の失敗 (InnerException が `AuthenticationException`) は先に判定して専用のメッセージ (読み出しと本文のある書き込み)。本文の無い書き込み (`request.Content == null` = 削除だけ) は、つながる前の失敗でも TLS の失敗でも `WriteResultUnknown` (送った後に応答なしで切られると SocketsHttpHandler が自動で送り直し (待ち受けが続けば何度も)、その接続の失敗が同じ分類で上がるので「送られていない」と言い切れない)。本文のある要求は送り直されない (前提。`FileMakerConnectionTest` の「送った後に切られた要求」が本物のソケットで固定)。そのため本文の無い POST (引数なしのスクリプト) には `SendAsync` が空の本文を付ける (送る形は本文 null と同じ `Content-Length: 0`・`Content-Type` なし。スクリプトが送り直しで 2 回以上動かない)。分類の無い例外 (HTTP の送信を差し替えたとき)・タイムアウトは今までどおり結果不明
- エラー: `FileMakerException` (`Kind`: Authentication / NotFound / InvalidRequest / NotSupported / ServiceUnavailable / WriteResultUnknown / Unknown)。ファイルを開けない `802` (実物は 501) は NotFound だが、「表・行・ファイルが無い」として読み飛ばす所 (値一覧のシステムの表・オブジェクトフィールドの読み出し) では除く (`IsFileUnavailable`)。長すぎる URL の 414 は InvalidRequest。応答の `error.code` (文字のまま。`-1023` のような負の値もある) / `error.message` を入れる。JSON でないエラーの応答も `FileMakerException` にする。パスワード・接続文字列は入れない

### 定義のファイル (FileMakerMetadataFile)

- 表と列の定義・値一覧を、デザインのプロジェクトのサーバー専用ファイル `ServerFiles/filemaker.<データソース名>.metadata.json` に置く (本体の `DesignDataFileManager` の ServerFiles。
  デザインと一緒に App.zip で配られ、画面へは送られない)。デザイナとアプリが同じファイルを読み、どちらも動いている間に `$metadata` を取りに行かない
- ファイル名のデータソース名は、文字 (`char.IsLetterOrDigit`。日本語なども残す)・`_`・`-`・`.` 以外を `_` にする (OS に依らない)
- `FromProject(projectDirectory)` = デザイナ (`ReadProjectServerFile`。毎回読み、中身が変わっていれば読み直す)。
  `FromDeployedDesign(designFileDirectory)` = アプリ (`GetServerFile`。App.zip の更新日時と大きさが変わったときだけ zip を開く = デプロイし直せば次の要求から新しい定義・再起動不要)
- ファイルが無ければ表は無い (デザイナに FileMaker の表が出ない・アプリはモジュールの表が無いエラー)。デザイナのデザインチェックは本体の「テーブル … が存在しません」(モジュールごと) に加えて、メタ情報の更新の案内をデータソースごとに 1 件出す (`FileMakerDesignerInitializer.CheckMetadata`)。ファイルに無い表は `NotFound` で「メタ情報を更新して (デプロイし直して)」と案内する
- 更新 (`UpdateAsync(connection, projectDirectory)`。Tools > FileMaker のメタ情報を更新): FileMaker から読み、書く内容を読み直して確かめてから `WriteProjectServerFile` で置き換える
  (途中で失敗しても前のファイルが残る)・同じファイルの更新は直列にする。読んだ定義は差し替えるだけで書き換えない (並行して読む要求がある)

### 値一覧 (2026-11-16 決定)

- **取り込みはメタ情報の更新のときだけ。** `FileMakerMetadataFile.UpdateAsync` が `FileMaker_ValueLists` (一覧) と `FileMaker_ValueList_<名前>` (値。`FirstValues` / `SecondValues`) を読み、
  ファイルの `ValueLists` (名前・値・表示) と列の `ValueList` (`$metadata` の注釈 `com.filemaker.odata.EnumType` の値そのまま。属性の形と `<String>` の子要素の両方) に書く
- 名前に `/` `(` `)` などがある値一覧は、実物 26.0.3 がシステムの表 `FileMaker_ValueList_<名前>` を名前で指せず 400 / `-1002`。そのときは `$metadata` の
  `<EnumType Name="値一覧の名前"><Member Name="値"/>...</EnumType>` の値で代える (値だけ・表示は無い。`FileMakerTableDefinition.ParseEnumTypes`) (2026-12-04)
- 一覧の表が NotFound / Authentication / InvalidRequest なら値一覧なしで更新を続ける (値一覧を公開しない版・権限なし)。値一覧 1 つの表が同じ失敗なら、その値一覧だけ除く。ほかの失敗 (5xx など) は更新の失敗 (前のファイルが残る)。
  ファイルを開けない (`802`。種類は NotFound) は「無い」ではないので読み飛ばさず、更新の失敗にする (`IsUnreadableSystemTable` が除く)
- **画面へは Enum の定義に写す (SpecDocs で AI に指示)。** SelectField の `EnumName`。理由: 本体の Enum は 値 ≠ 表示・カンマを含む値を扱える。値一覧のシステムの表はキーが無く応答の形も実物で未確認なので、
  画面のたびに読むモジュールにしない (フィールドごとの実行時の読み出しを増やさない)。列の `ValueList` と値一覧の名前を推し量って結ばない (合わなければ人に聞く)
- 実行時 (アプリ) は値一覧を読まない

### スクリプトの実行 (2026-11-16 決定・2026-12-02 本体の「名前で呼ぶ処理」の口に載せ替え)

- **ExecuteSqlField のストアドプロシージャ (`CommandType = StoredProcedure`・文 = スクリプト名) を FileMaker のスクリプトにする。** 公開のスクリプト API は足さない (呼ぶ側が無い)。
  本体の `ExecuteSqlFieldDataIO` がデータソースのコネクター (`IDbAccessor.GetConnector`) を見て `ConnectorProcedureCall` を組む → `FileMakerConnector.CallProcedureAsync` (`IDataSourceProcedureConnector`) → `FileMakerConnection.RunScriptAsync` → `POST {db}/Script.{名前}` (名前は URL エンコード。前後の空白は本体が除く)
- 引数 (`Arguments` = 入力 / 入出力のパラメータ): 0 個なら本文なし、1 個なら `{"scriptParameterValue": その値}` (null は `""`)、2 個以上なら `{"scriptParameterValue": {"名前": 値, ...}}`。
  値は本体がフィールドの値のまま渡す (設定の DbType は見ない)。文字・数値 (末尾の 0 は落とす・bool は 1 / 0)・日付時刻は KeyText の文字
- 結果: 200 のときだけ成功。`scriptResult.code` (数値でも数字の文字でも読む) と `resultParameter`。HTTP の結果とスクリプトの結果を分ける。code ≠ 0 は `FileMakerException` (InvalidRequest・ErrorCode = code・メッセージに resultParameter)。
  `ReturnValue` と `OutputValues` (`OutputNames` = 出力 / 入出力のパラメータと同じ数・同じ順) の全部に resultParameter を入れる。方向が戻り値のパラメータと「実行の結果」に `ReturnValue` を当てるのは本体 (実行の結果は Reader のときだけ捨てる。戻り値のパラメータは Reader でも入る)
- 名前に `(` `)` `/` `&` などがあるスクリプトは、実物 26.0.3 が名前では URL を読めずに 400 / `-1002` (実行されない) で断る。この `-1002` のときだけ、`$metadata` の Action の注釈
  `com.filemaker.odata.ScriptID` (`FMSID:n`) を 1 回読んで (プロセスの間持つ)、`POST {db}/Script.FMSID:n` で呼び直す。ID が無ければ元のエラー (2026-12-04)。
  連携用のアカウントで呼ぶとき、「スクリプトの実行」の権限が無いアカウントは 200 + `scriptResult.code` 9
- 送り直さない (書き込みと同じ)。送ったあとの通信失敗・5xx・想定外の応答は `WriteResultUnknown`。SQL 文 (`CommandType = Sql`) は本体が断る (コネクターに届かない。あるモジュールの書き込みは書く前に断る)
- 本体の口: `ExecuteSqlFieldDataIO` がコネクターのデータソースでは `IDbAccessor.ExecuteSqlCommandAsync` を呼ばずにコネクターへ流す。表を持たないモジュールの Standalone は保存に追加・更新・削除が無いときに走る (`ModuleDataIO` の保存)。
  行の保存と一緒に動かす設定で、行を書いた後にスクリプトが失敗したら、書いた行は本体が `UnrevertedRecords` に載せる。スクリプトが FileMaker に書いたものは本体は知らない
- テスト: `FileMakerScriptTest` (`CallProcedureAsync` を直接呼ぶ。要求と結果) / `MockScriptTest` (モックを相手に本体の `ModuleDataIO` の保存から)

### FileMaker のアカウントでのログイン (2026-11-16 決定)

- **ライブラリは確認だけ (`FileMakerConnection.VerifyAccountAsync(accountName, password, identityScript)`)。Controller・Cookie・利用者の表はホスト (Example)。** 失敗は例外でなく `FileMakerAccountResult` で返す
- 利用者のアカウントで `GET {db}` を 1 回 (送り直さない)。401 / 403 (Authentication) = InvalidCredentials、ほかの失敗 = Failed (メッセージは FileMaker の例外ならその文言、ほかは型名だけ)。空の名前・空のパスワード・`:` を含む名前は送らずに InvalidCredentials
- 利用者の要求は別の HttpClient (Cookie を持たない・リダイレクトに従わない。テストでは差し込んだ handler)。連携用の接続 (HttpClient・定義のキャッシュ) を汚さない。パスワードは結果・メッセージ・例外・ログに入れない (`AccountCredentials.ToString` は名前だけ)
- identityScript を渡すと同じアカウントで実行し、結果の JSON `{"accountName": 必須・空でない, "privilegeSetName": 任意}` を使う。code ≠ 0・JSON でない・accountName が無い = Failed。渡さなければ入力された名前
- Example: アカウント名で `LoginAccountStore.FindByExternalLoginNameAsync` (AppUser の外部ログイン名 = メール) → 無ければ 401。ロックは `LoginLockout` (鍵は `FileMaker:` + 名前・FileMaker に届かない失敗と未登録は数えない)。
  Cookie の provider は `FileMaker` (外部 IdP に無い名前なのでログアウトは Cookie を消すだけ)。データの読み書きは連携用のアカウントのまま

### オブジェクトフィールド (2026-11-20 実装: 専用のフィールド FileMakerContainerField)

FileField には結ばない (2026-11-16 の判断のまま: 本体の保存先にレコードを渡す口が無い・DB 列格納は CLB 専用の Guid の列が要る)。
代わりに、オブジェクトフィールド 1 つを扱う専用のフィールドをクライアント用パッケージに置いた (プリザンター版の添付のフィールドと同じ作り)。

- **列**: `$metadata` の `Edm.Binary` / `Edm.Stream` は `FileMakerColumnKind.Container` (メタ情報のファイルにも `"Kind": "Container"`)。本体へは文字の列 (`RawDbTypeName` = `filemaker_container`)。
  主キーがオブジェクトフィールドなら ROWID をキーにする (行は `T(ROWID=n)` で指す。上の「名前の対応」)
- **読む**: 一覧・詳細で中身もファイルの有無も読まない。`$select` に書かず、値はいつも `{}` (= 有無は分からない)。
  理由: 公式資料では既定の応答にオブジェクトは入らず (`$select` に書いたときの応答の形は資料に無い。第三者 fm-odata-client は「クエリでは返らない」)、有無を軽く知る手段も資料に無い。
  `$value` を行ごとに読むと N+1。名前を一覧に出したいときは FileMaker 側に `GetContainerAttribute ( フィールド ; "filename" )` の計算フィールドを作って TextField で出す (文書に案内)
- **書く値** (クライアントの値 = JSON の文字。`FileMakerContainers`):
  `{"Name","ContentType"?,"Base64"}` = 差し替え / `{"Deleted":true}` = 消す / それ以外 (`{}`・null・`""`・`{"HasFile":...}` = 読み直さない保存の後の状態) = 送らない。
  送るのは Name・ContentType・Base64 だけ。形が不正 (JSON のオブジェクトでない・Name が無い・Base64 が読めない・空の Base64・Base64 と Deleted の両方) なら `InvalidRequest` (要求を送らない)
- **書き込みの要求**: ほかの列と同じ PATCH / POST の JSON に入れる。差し替え = `"F": Base64`・`"F@com.filemaker.odata.Filename": 名前`・(種類があれば) `"F@com.filemaker.odata.ContentType": 種類`
  (公式「Create a record with a file in a container field」「Update ... Base64」。種類が未指定の場合、PNG・JPEG・GIF・TIFF・PDF のシグネチャは FileMaker の自動判定を使い、それ以外は `application/octet-stream` を明示する。
  注釈が無いと実物 26.0.3 は Base64 の文字をそのままテキストとして保存する。`application/octet-stream` を付けても名前が `.txt` なら実物は `text/plain` で保存する)。
  消す = `"F": null` (第三者 fsans/fms-odata-spec 07-containers が根拠。公式に削除の書き方は無い)。作成では消すものが無いので差し替えだけ送る。
  1 要求なので順番・途中失敗の問題は無い。送る列が無くなった更新 (オブジェクトの値が送らないものだけ) は PATCH を送らず、条件に合う行があるかを返す。
  バイト列の `PATCH T(key)/F` (公式。画像と PDF だけ) は使わない (ほかの列と 1 要求にできない・種類が限られる)
- **条件・並び・集計・結合**: オブジェクトの列を使うと `FileMakerException` (`ODataBuilder` の `Scope.Resolve` → `OData.CheckColumn`。許すのは一覧の結果の列だけ)
- **ダウンロード**: `FileMakerContainers.GetContainerAsync(db, io, designData, module, id, field)` → `FileMakerContainerFile?` (db = ホストが FileMaker のコネクターを渡した `IDbAccessor`)。
  手順 = モジュールのデータソースのコネクター (`db.GetConnector`) が `FileMakerConnector`・フィールドの型名が `FileMakerContainerFieldDesign`・DbColumn がオブジェクトの列・Id のフィールドがキーの列 (1 列) →
  `io.GetListAsync` (Id の一致・そのフィールドだけ。モジュール・行・フィールドの権限と論理削除が効く。読めないフィールドはデータから外れる) →
  本体が読んだ行の Id から書き込みと同じキー (`KeyLiteral`。ROWID の表も同じ書き方) を作り `GET {表}(キー)/{F}/$value` (`Accept: */*`。読み出しなので再試行) → 中身が空でなければ名前と中身。
  満たせなければ null (理由は区別しない・例外にしない)。名前は応答の Content-Disposition、無ければ「列名 + Content-Type から決めた拡張子」(png / jpg / gif / tif / pdf)。
  実物 26.0.3 は `Content-Disposition: attachment; filename="名前"` に UTF-8 のバイトをそのまま入れる。.NET は Latin-1 で読むので `FromRawUtf8` で読み直す (2026-12-04)。
  ファイル名は `%` を `%25`・`'` を `%27` にして注釈に書く (実物は注釈の名前の `%XX` を戻して保存し、生の `'` は 400 / `8310`)。`"` / `\` / `/` はそのまま送る (実物は `"` / `\` を `_` に置き換え (`%22` / `%5C` でも同じ)、生の `/` はパスの区切りとして最後の `/` より後ろだけを名前にする (`a/b.txt` → `b.txt`。`%2F` なら `-`) = FileMaker の仕様による制限)
  404・204・0 バイトはファイルなし (ファイルを開けない `802` は NotFound でもファイルなしにせず例外)。Controller はライブラリに持たせない (Example の `FileMakerContainersController`: `[Authorize]`・GET・`application/octet-stream` + `attachment` + nosniff・ファイル名の安全化)
- **画面のフィールド** (`FileMakerContainerField`): 名前 (分かるときだけ) かダウンロードのリンク・ファイルを選んで差し替え・選んだものの取り消し・消す印を付ける / 外す。
  リンクは保存済みのレコードで、差し替え・消す印が無く、無いと分かっていないとき (有無が分からないときも出す。無ければ 404)。`<a download>` にする (付けないと Blazor が画面の移動にする)。
  一覧の行は分かっているときの名前だけ。検索の部品なし・スクリプトに値を出さない・変更が無ければ送らない・`AcceptChanges` で `{"HasFile":true,"Name":...}` / `{"HasFile":false}` にして `NotifyStateChanged` (本体の読み直さない保存はほかのフィールドを描き直さないので、呼ばないと「未保存」の印が残る)。
  空のファイル (0 バイト) は `SetFileAsync` が入力エラーにして入れない (前の値のまま)。
  必須は「無いと分かっている」(新しいレコード・消す印・`HasFile:false`) ときだけ止める。上限 (`MaxFileSizeMB`・既定 10) は画面での確認だけ (サーバーは大きさを確かめない)。
  `IConfirmCopyFieldDesign.NeedCopy => false` (コピーで写さない)。ダウンロードの URL は `FileMakerContainerFieldDesign.DownloadUrl` (`api/filemaker/containers/download?module&id&field`)
- **モックの根拠**: 既定の応答に入れない = 公式 (container と summary 以外を返す)。`$select` / `$filter` / `$orderby` / `$apply` に書くと 400 = 資料に形が無いので通さない (コネクターは書かない)。
  `$value` = 公式 (保存した種類の Content-Type で中身)。Content-Disposition (UTF-8 のバイトのまま) = 実物 26.0.3。空は 204 = OData v4 の規格 (値が null の `$value`)。
  `Accept: application/octet-stream` だけなら中身でなく名前を text/plain = 第三者の報告 (実物 26.0.3 は画像・PDF では名前、テキストと octet-stream で保存したものでは中身 (種類は octet-stream)。`Accept: text/plain` はどの種類でも名前。`*/*` は中身 = `LiveContainerModuleTest`)。JSON の Base64 と注釈 = 公式。
  実物 26.0.3 で合わせたもの (2026-12-04): 名前の `%XX` を 1 回戻す (正しくない `%` はそのまま)・生の `/` は最後の `/` より後ろだけ・戻した後の `"` / `\` は `_`・`/` (`%2F`) は `-`・生の `'` は 400 / `8310`、名前が無ければ `Untitled.txt` (text) / `Untitled.png`、
  種類の注釈が無く画像・PDF でない中身は Base64 の文字を text/plain の中身として保存し名前もその文字、`application/octet-stream` を指定しても名前が `.txt` なら text/plain。
  種類は先頭バイトから推し量る (PNG・JPEG・GIF・TIFF・PDF・ほかは octet-stream) = 公式。null で消す = 第三者。`""`・読めない Base64・知らない注釈・値の無い注釈は 400 = 資料に無いので通さない。
  オブジェクトの型は `Edm.Binary` = Docs/05 A02 (22.0.2 の公開 XML。版により `Edm.Stream`)

### モック (FileMaker.Mock)

OData API のうちコネクターが使う部分を SQLite のインメモリで動かす: `GET /fmi/odata/v4/{db}/$metadata` (EDMX)、
`GET /fmi/odata/v4/{db}/{table}` (`$filter` / `$select` / `$orderby` / `$top` / `$skip` / `$count=true`・`@odata.nextLink`)、
`GET /fmi/odata/v4/{db}/{table}?[$filter=...&]$apply=` (コネクターが送る形だけ: `groupby((...),aggregate(...))` / `aggregate(...)`。関数は sum / min / max / average / countdistinct。`$filter` のほかの $ オプションと一緒は 400)、`GET {table}/$count`、`{table}(キー)` / `{table}(ROWID=n)` の `GET` / `PATCH` / `DELETE`、`POST`、
条件つきの `PATCH` / `DELETE {table}?$filter=...` (コネクターは条件つきの更新に PATCH を使う。DELETE は使わない)、Basic 認証。
実物の形に寄せてある: `$metadata` の型名は `<表>_`・主キーの無い表は Key を書かない・`ROWID` / `ROWMODID` は Property に並べず既定の応答にも入れない (`$select` すれば返る。ROWMODID は更新で増える)・
`return=minimal` の作成は 204 + `Location: {table}(ROWID=n)`・無いキーへの PATCH は If-Match なしなら 201 で行を作り、`If-Match: *` なら 404 / `-1023`。
実物 26.0.3 で確認して合わせたもの (2026-12-03): 作成の応答 (既定 201 + 本文 + `{table}('キー')`・minimal 204 + `preference-applied` + `(ROWID=n)`)・無いキーの PATCH / DELETE (404 / `-1023`)・
`$count` の `Accept: text/plain` は 400 / `406`・`$apply` の `filter(...)` は 400 / `-1002` で条件は `$filter` (集計の前に当たる)・行の無い集計 (軸なし 1 行・軸あり 0 行)・集計値の `"別名@type"` の注釈・
`count` / `$count` の集計は `-1002`・`contains` の `%` `_` はワイルドカードで `\` はエスケープ・比較と `contains` は大文字小文字・全角半角・かなを区別・並びは序数で空は昇順の先頭・
`ne` / `not` は空の行を返さない・`$filter` の `''` は `-1002`・書き込みの `""` は空・区切りのカンマ / 日時のコロンの `%2C` / `%3A` は 400 (`8309` / `-1002`。文字の値の中は通る)・
タイムスタンプのリテラルは `Z` で終わるものと日付だけ (時差つき・`Z` なしは `-1002`)・URL は 8,176 バイトまで (超えると 414・本文 HTML)・
無いファイルは 501 / `802` (`$metadata` は XML のエラー)・無い表は 404 / `-1020`・無い列は 400 / `8309`・誤ったパスワードは 401 / `212`・
条件つきの PATCH は 200 / DELETE は 204 で `fmodata.affected_rows` (0 件でも行を作らない・ETag なし・If-Match は見ない)。
2026-12-04 に合わせたもの: 囲まない `Id` / `Count` は `-1002`・数字は有効数字 6 桁に丸め `IEEE754Compatible=true` のときだけ文字の数・`$apply` は 1 回 10,000 組で `$orderby` / `$top` / `$skip`・
一覧の `@count` / `@nextLink` / `$skiptoken`・条件つきの PATCH の本文 (更新後も条件に合う行)・`$value` の Content-Disposition・入力値の制限のコード (必須 509・一意 504・最大文字数 511・値一覧 506・更新で必須を空 8309)・
ロック中の行は 301・スクリプトの ID (`FMSID:n`) と記号のある名前の `-1002`・`EnumType` の Member・スクリプトを実行できないアカウントの code 9・無効にしたアカウントの 401 / `210`。
ほかに、値一覧のシステムの表 (`FileMaker_ValueLists` / `FileMaker_ValueList_<名前>`・`PublishValueLists = false` で 404)・`$metadata` の `EnumType` 注釈・スクリプト (`POST {db}/Script.<名前>`。
`scripts` の action = result / echo / identity / error / count。無いスクリプトは 404 / `-1029` (実物 26.0.3 で確認))・2 つ目以降のアカウント (`accounts`。違えば 401)。
オブジェクトフィールド (`type: container`・`Edm.Binary`): 既定の応答に入れず、`$select` / `$filter` / `$orderby` / `$apply` は 400・`GET {table}(キー)/{F}/$value`・作成 / 更新の JSON の Base64 と注釈 (根拠は上の「オブジェクトフィールド」)。
定義と初期データは `mock-data.json` (架空のサンプル)。コネクターが送らない構文は 400 で拒否する (通ってしまうと実物で落ちる形に気付けない)。
実物と違う点は `Docs/FileMakerMock.md` に書く。

## 決めてあること (2026-11-16)

- **通常のモジュールは OData API。** 理由は上記
- **`DataSourceType` は `Connector`。** FileMaker かどうかは接続文字列の `Provider=FileMaker` で見分ける (2026-12-02: 本体のコネクターへの載せ替えで `PostgreSQL` から変更)
- **対象の表を設定で列挙しない。** ファイルが公開する表の全部
- **保存はデータソースごとに確定する。** FileMaker への書き込みは 1 件ごとに確定し、トランザクションに入らない・ロールバックで戻らない。DB と混ざる保存も拒否しない (NetSuite 版と同じ理由)
- **連携用のアカウント 1 つでつなぐ。** 利用者ごとの認可は CLB (モジュールの権限) が担保する
- **OptimisticLockingField・論理削除の条件つきの更新は、条件つきの PATCH 1 回 (`PATCH {表}?$filter=キー and 版 and 条件`) で書き、`fmodata.affected_rows` で書けたかを知る (2026-12-03)。**
  条件の判定と書き込みが 1 要求の中なので、確かめてから書くまでの間に別の更新が入らない。件数のヘッダーが読めなければ結果不明 (送り直さない)。
  ETag / `If-Match` の版は使えない (実物 26.0.3 は ETag を返さず、条件つきの PATCH の `If-Match` を見ない)
- **結合先の列での条件・一覧をまたぐ条件 (exists) は、別の表を先に読んで値を集め、主表の一致の条件にする。** $expand で親を絞る・並べる形は実物で確かめられていないので使わない。
  受け付けない形は拒否する (黙って別の結果を返さない)
- **結合先の列での並びは、条件に合う行を全部読んでメモリで並べる** (`MaxRows` まで)
- **1 回の要求に入らない数の値は、収まる条件だけを要求に書き (値の多い一致は組に分ける)、残りの条件は読んだ行をメモリで評価して、メモリで重ね・並べ・ページを切る。** 要求の数は条件の大きさに比例する程度に収める。黙って切り捨てない (`MaxRows` を超えたらエラー)
- **集めた値との一致の `not` は、空の行を `$filter` に明示して書く。** FileMaker の `not` が空の行をどう扱うかに頼らない (上記)
- **集計は `$apply` (公式の関数だけ)。行数は `countdistinct(キー)`。** 日付の期間の軸は日付ごとに集計してメモリで丸めてまとめ直す (本体が DB で集計したときと同じ値・型・並び)。$apply で書けない集計は行を読んでメモリで集計する
- **表の定義はデザインのサーバー専用ファイルから読む。** 実行時に `$metadata` を取りに行かない。ファイルに無い表はエラー (メタ情報の更新とデプロイし直しを案内する)
- **日付の列と日時の値の比較は DB と同じ意味にする** (日付を 0:00 の日時として比べる。時刻のある日時と等しい行は無い。
  なので等しくない (NotEqual)・In の否定は空でない行だけ、等しい (Equal) は 0 行。より大きい / 以上 = 翌日から・より小さい / 以下 = その日まで。
  日時の列と日付の値は値を 0:00 の日時に。集めた値の突き合わせ・結合 (`ReadJoinAsync`) の突き合わせも結合先・当てる列の種類に寄せる = `OData.NormalizeFor`)
- **Starter (ホストのテンプレート) には組み込まない。** 使うアプリが結線を足す
- **値一覧はメタ情報の更新で取り込み、Enum の定義に写す。** 画面のたびに FileMaker から読まない (上記)
- **スクリプトは ExecuteSqlField のストアドプロシージャ。** 本体の名前で呼ぶ処理の口 (`IDataSourceProcedureConnector`) で受ける。送り直さない (上記)
- **FileMaker のアカウントでのログインは、ライブラリは確認だけ・結線はホスト。** データは連携用のアカウントのまま (上記)
- **オブジェクトフィールドは専用のフィールド (`FileMakerContainerField`) で扱う。FileField には結ばない。** 一覧・詳細では中身を読まず、書き込みはほかの列と同じ JSON に Base64 で入れ、ダウンロードはホストの口から (上記)
- **読み取りの権限が無いモジュール (書くだけの画面) では、保存の後も選んだファイルが「未保存」の表示のまま残る。コードでは直さない (2026-11-20)。** 表示が残るだけで、もう一度送られることはない。
  読んだ値を保存済みに読み替えると、ダイアログで編集する一覧の行などで、まだ保存していない選んだファイルを失うため

## 守ること

- 本体は core のリポで変える (このリポから直接編集しない)。足りない口はユーザーに相談
- ホスト (Starter) に置くべきもの (Controller・DI の要求) をライブラリに持ち込まない
- 実物の FileMaker Server で確かめていないことを「確認済み」と書かない
- 公開リポジトリ。ホスト名・アカウント・パスワードの実物をコード・テスト・ドキュメントに書かない
- 利用者向けの文書 (README・Docs) は日本語。会社名の表記は Codeer

## 版と公開

- 公開済み (nuget.org・2026-12-05): `.Server` 0.1.1・`.Designer` 0.1.1・無印 0.1.0。参照する本体は `Codeer.LowCode.Blazor` / `Codeer.LowCode.Blazor.Designer` 1.3.76。Git のタグは付けていない
- 3 つの csproj は `GeneratePackageOnBuild` なので、Release でビルドすると nupkg ができる。版 (`<Version>`) は変えたパッケージだけ上げる (無印は 0.1.1 で変えていないので 0.1.0 のまま)
- 公開済みの版の番号で作り直さない。次に直したら 0.1.2 以降
- `PackageReleaseNotes` は英語で、機能名 1 行ほどに短く。版を上げるたびに前の版の文を消して書き直す
- 公開 (nuget.org への push) は、パッケージの公開の権限を持つ人が行う。公開の後、nuget.org の版の一覧に出ていることを確かめる
- 本体のパッケージの版を上げたら、本体の `ModuleDataIO` を通すテスト (`Mock*Test`) で確かめる

## 実物の検証環境 (リポに無いもの)

- 実物のテスト (`Live*Test`・`LiveFileMakerDesignerTest`) が相手にしていた FileMaker Server (26.0.3 評価版・WSL 2 の Ubuntu 24.04・`https://localhost`・既定の自己署名の証明書) と検証用のファイル `CLBFileMakerTest` は、前任者の手元にあり、リポには入っていない。ファイルの作り方の手順書もリポに無い。
  作り直すときの手がかりは、モックの `mock-data.json` (表・値一覧・スクリプト)・`Harness/LiveSchemaHarness.cs` と各 `Live*Test` の冒頭のコメント (表 `Attachments` / `Validations` / `StatusMaster`・権限の違うアカウント・ゲストを有効にした別のファイル)
- 接続先とパスワードは環境変数 (`Harness/LiveHarness.cs` の `LiveEnv`)。権限の違うアカウントのパスワードは `CLB_FILEMAKER_TEST_<種類>_PASSWORD` (無ければそのテストは飛ばす)
- WSL 2 で FileMaker Server を動かすと、WSL は使っていないと止まり FileMaker Server も落ちる。WSL のプロセスを 1 つ動かし続けておく (例 `wsl.exe -d Ubuntu -- sleep infinity` をバックグラウンドで)
- 実物のテストを流している間は、同じファイルを FileMaker Pro で操作しない
- テストの後は、作った行が残っていないことを `$count` で確かめる (前任者は検証用のファイルの各表が 0 件・`StatusMaster` が 3 件・`CLBBulk` が無いことを見ていた)

## 未検証・未実装 (2026-12-04 時点)

**実物で確かめたのは、表 1 つ (`CLBFileMakerTest`。2026-12-03) と、モックと同じ 7 表などを設定した検証用のファイル (2026-12-04。下の「2026-12-04 に確かめたこと」) で出来ることまで** (FileMaker Server 26.0.3 評価版・WSL 2 の Ubuntu 24.04・`https://localhost`)。ほかのテストは HTTP の偽物とモックが相手。
実物の確認は `Live` で始まるテストのクラス (`[Explicit]`・環境変数で接続先とパスワードを渡す。値はコードに書かない)。

### 実物 26.0.3 で確認済み

- 認証付きの `$metadata` / 表の読み出し / `$count`。定義の取り込み (主キーの `<Key>`・`Computed` と `Permissions` (Read) の読み取り専用・`Edm.DateTimeOffset` のタイムスタンプ・日本語の列名)
- 本体の `ModuleDataIO` を通した一覧・件数・完全一致と部分一致の検索・並びとページ・登録 (主キーは FileMaker の自動入力の UUID を応答から読む)・再取得・更新・削除・無いキーの更新 (失敗・行を作らない) と削除 (0 件で通る)
- `LiveSingleTableTest` (文字の列 `Name` で): 空の値 (null・`""`) と 3 値論理の条件、記号・日本語・絵文字・改行・長い文字の読み書きと検索、`In` に 3,000 個の値 (要求の分割)、
  タイムスタンプ (壁時計) の条件と並び・日付の値との比較、集計 (件数・タイムスタンプの最小 / 最大・文字の軸・タイムスタンプの日付の期間・集計後の絞り込み / 並び / 上限)、
  同じ表へのリンクの表示名・リンク先の列での検索と並び・一覧をまたぐ条件、読み取り専用の列、定義のファイルの更新、条件つきの更新 (下記)
- `$count`: `{t}/$count` は `text/plain` の数字。`Accept: text/plain` を含むと 400 / `406` (`*/*` と `application/json` は通る)
- `$apply`: `filter(...)` の変換は 400 / `-1002` で、条件は `$filter` と併用する (集計の前に当たる)。`countdistinct` をキーの列に使える。`count` / `$count` の集計は `-1002`。
  行の無い `aggregate(...)` は 1 行 (軸ありの `groupby` は 0 行)。集計値に `"別名@type"` の注釈が付く
- 文字の比較: `eq` / `contains` は大文字小文字・全角半角・かなを区別する。`contains` の `%` `_` はワイルドカードで `\` はエスケープ。`$filter` に `''` (長さ 0 の文字) は書けない (`-1002`)。書き込みの `""` は空
- 並び: 文字は序数 (文字コード順)。空は昇順の先頭 (降順の最後)
- 空の行: `ne` / `not (...)` は空の行を返さない
- 日時のリテラル: `Z` で終わるものと日付だけ (時差つき・`Z` なしは `-1002`)
- URL: `$select` / `$orderby` の区切り・関数の引数・日時のコロンを `%2C` / `%3A` にすると 400 (`8309` / `-1002`。文字の値の中は通る)。長さは 8,176 バイトまで (超えると 414・本文は HTML)
- 作成: `Prefer` なしは 201 + 本文 + `Location: {t}('キー')`。`return=minimal` は 204 + `preference-applied` + `Location: {t}(ROWID=n)`
- 無いキーの PATCH: `If-Match` なしは 201 で行を作る。`If-Match: *` は 404 / `-1023`。無いキーの DELETE も 404 / `-1023`
- 条件つきの PATCH / DELETE (`{t}?$filter=...`): PATCH は 200・DELETE は 204 で、ヘッダー `fmodata.affected_rows` に変わった行の数 (0 件でも同じステータスで、行を作らない)。
  PATCH の本文は `{"@context": ..., "value": [...]}` (更新した行のうち、更新後も条件に合う行。条件の列を書き換えると、書けても空)。ETag は返らず `If-Match` の版は無視される。`ROWMODID` は `$filter` に書ける。本文 `{}` の条件つきの PATCH は 400。
  コネクターの条件つきの更新 (キー + `Where` / 文字の列を版にした `ExpectedVersion`・版が null = 列が空) が、合う → 書く・合わない → 0 件で書かない・無いキー → 0 件で行を作らない、を記号・日本語の値でも確認
- エラー: 無いデータベース (ファイル) は 501 / `802` (`$metadata` は XML のエラー)・無い表は 404 / `-1020`・無い列は 400 / `8309`・誤ったパスワードは 401 / `212`。
  誤ったパスワードを重ねると、連携用のアカウントが約 5 分ロックされる (ロック中は 401 / `214`)。テストで誤ったパスワードを続けて送らない
- 無いスクリプトは 404 / `-1029`
- 既定の自己署名証明書 (`Claris Self Signed Certificate`) は OS の検証で `RemoteCertificateNameMismatch, RemoteCertificateChainErrors`。コネクターは証明書の検証を無効にしない。
  接続文字列の `CertificateThumbprint` に拇印を書くとその証明書だけ信頼する (`FromDataSources` の接続で SHA-1 / SHA-256 とも一覧とログインの確認が通り、拇印なし・1 文字違う拇印は TLS で止まる = `LiveCertificateTest`)
- 実物で見つけて直したもの: 件数の `Accept: text/plain`・URL の `%2C`・`$apply` の `filter(...)`・`$metadata` の XML のエラー・無いファイルの `802`・長すぎる URL の 414 (上の「接続」「集計」)

`Docs/04_research_request.md` の質問への回答が `Docs/05_filemaker_odata_research_results.md` (公式資料・公開された応答と XML・第三者の検証。実機の測定は 0 件)。

裏が取れた前提 (`Docs/05` で「前提どおり」):

- `$select=ROWID,ROWMODID` で ROWID / ROWMODID を読める (B19)。文字・数字のキーの書き方 `T('x')` / `T(1)` と `T(ROWID=n)` の形 (C23)
- `$count=true` の件数は `$filter` のあと・`$top` / `$skip` の前 (B16)。1 回の上限は 10,000 行で、超えると続きのリンクを返す (B17)
- エラーの封筒は `{"error":{"code","message"}}` (D37)。スクリプトトリガは OData では動かない (C29)

違ったので直した前提:

- `$metadata`: 型名は表名と一致しない (`<表>_`)・`<Key>` の無い型がある・ROWID / ROWMODID は Property に無い (A03) → `EntityType` 属性で型を引き、`<Key>` の無い表に ROWID を足す (ROWID は列として `$select` に書く)
- 読み取り専用の注釈: `Org.OData.Core.V1.Computed` だけでなく `Calculation` / `Summary` / `Global` / `Permissions` (Read) (A04) → 判定を 1 か所にまとめた
- 一覧の封筒は短い `@context` もある (B09) → 両方を読む
- 作成の応答は本文が無い (204) ことがあり、Location は主キーのある表でも `(ROWID=n)` になりうる (C21) → Location を読み直してキーを得る。null の列は送らない
- 無いキーへの PATCH は 201 で行を作る (C22) → `If-Match: *` を付ける
- 件数だけなら `{t}/$count` (B16) → 件数をこの口にした

### 2026-12-04 に確かめたこと

モックと同じ 7 表・値一覧・スクリプト・アカウントを設定した検証用のファイルで、実機テスト (`LiveSchemaTest` / `LiveContainerTest` / `LiveContainerStorageTest` / `LiveTypesTest` / `LiveJoinAggregateTest` /
`LiveWriteFailureTest` / `LiveLockTest` / `LiveLargeReadTest` / `LiveScriptAccountTest` / `LiveSingleTableTest` / `LiveContainerModuleTest` (サンプルアプリのサーバーの経路 = 本体を通した添付の保存とダウンロードの入口)) を流した。確認済みの範囲の正本は `Docs/TODO.md` の 1。見つけて直したもの:

- 列名はいつも `"..."` で囲む (`Id` / `Count` は囲まないと `-1002`)・書き込みの数値は文字 + `IEEE754Compatible=true` (JSON の数値の小数は有効数字 6 桁ほどに丸まる)
- `$apply` の結果は 1 回 10,000 組で続きのリンクが無い → `$orderby` + `$top` / `$skip` で分けて読む
- `$value` の Content-Disposition は UTF-8 のバイトのまま → 読み直す
- 記号のあるスクリプト名・値一覧名は `-1002` → スクリプトは `FMSID:n` で呼び直し、値一覧は `$metadata` の `EnumType` で代える
- ファイル名の `%XX` は戻されて名前が変わる・生の `'` は 400 / `8310` → `%` と `'` を `%25` / `%27` にして送る (`"` / `\` は実物が `_` に置き換え、生の `/` は前が落ちる。送る前に断るのはやめた)

既知の制限 (テスト名 `既知の制限_` で実物の事実とコネクターの今の動きを固定):
`ROWMODID` は `$filter` に書け更新のたびに 1 増えるが、定義 (`$metadata` の Property) に無いので版にできない (送らずに `NotSupported`)・
ファイル名の `"` / `\` (実物が `_` に置き換えて保存する) と `/` (最後の `/` より後ろだけが名前になる)・更新で必須の列を空にすると 400 / `8309` "Incompatible types in assignment" (作成は `509`)・空のパスワードのアカウント (実物は Basic 認証を通すが、コネクターは送らずに InvalidCredentials)。
連携用のアカウントに見せていないフィールドは定義に出ないので使えない (一部の列だけ見えるアカウントでは、見える列だけの表になる)。

### まだ実物で確かめる必要があるもの

正本は `Docs/TODO.md` の 1 の「まだ確かめていないもの」。ほかに残る細部:

- **オブジェクトフィールド**: 参照で保存したオブジェクトの `$value`・Office などほかの種類・`text/plain` に変わる拡張子が `.txt` のほかにあるか・大きいファイルの上限 (20 MB までは通る)
- **書き込み**: 成功の応答だけが失われたときの作成 (今は `WriteResultUnknown` にして再送しない)。
  (ロック中の行は条件つきの更新も 400 / `301` の例外 = `LiveLockTest` で確認済み。複数行の条件つき更新の途中の失敗は、コネクターの条件つきの更新がいつもキーの一致を条件に含み 1 行だけが対象なので当てはまらない)
- **`$metadata` のほかの形**: 表名の日本語・空白・引用符、Nullable の付き方、`return=representation` の応答と `OData-EntityId`
- **アカウント**: identityScript の `Get ( CurrentPrivilegeSetName )` との違い
- **環境**: FileMaker Cloud、Windows 版の FileMaker Server・リバースプロキシを挟んだ構成 (URL の長さの上限など)、ファイルを閉じた状態の応答 (FileMaker Server の管理コンソールの資格情報が要る。ファイルの開閉に使う道具はリポに無い)、索引の言語を変えたフィールドの比較と並び、26.0.3 以外の版

未実装 (コネクターが未対応なだけで、FileMaker の制限ではないもの):

- QueryField のモジュール
- オブジェクトフィールドを FileField・ImageField に結ぶこと (上記。専用のフィールドで扱う)・一覧でのファイル名の表示 (計算フィールドで代わりにする)・ポータル (Data API)・繰り返しフィールドの 2 つ目以降
- 利用者本人の権限での接続・FileMaker Cloud (Claris ID)・OAuth
