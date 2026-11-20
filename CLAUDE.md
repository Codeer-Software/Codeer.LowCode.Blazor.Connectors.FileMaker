# Codeer.LowCode.Blazor.Connectors.FileMaker - Project Guide

## プロジェクト概要

Codeer.LowCode.Blazor (CLB) のモジュールを Claris FileMaker (FileMaker Server がホストするファイル) のテーブルに結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.FileMaker.Server` / `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` (MIT) として配布する。

- **ターゲット**: .NET 8.0 / C# (Nullable 有効, ImplicitUsings 有効)
- **本体リポジトリ**: `C:\tfs\codeer\Codeer.LowCode.Blazor` (参照用、直接編集しない)。本体は NuGet パッケージで参照する
- **作りの手本**: `C:\GitHub\Codeer.LowCode.Blazor.Connectors.NetSuite` (同じ構成の先行コネクター。プロジェクトの分け方・csproj・テストのハーネス・Example・Designer の結線はここに揃える)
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
│   ├── FileMakerDbAccessor.cs          # IDbAccessor のデコレータ (公開の入口)
│   ├── FileMakerConnection.cs          # 接続 1 つ: 認証・送信 (再試行・エラー分類)・定義・OData の読み書き・値一覧の読み出し・スクリプトの実行・利用者のアカウントの確認 (VerifyAccountAsync)
│   ├── FileMakerAccountResult.cs       # VerifyAccountAsync の結果 (Succeeded / InvalidCredentials / Failed)
│   ├── FileMakerConnectionSettings.cs  # ConnectionString "Provider=FileMaker;..." の読み取り
│   ├── FileMakerTableDefinition.cs     # OData の $metadata (EDMX) → 表と列の定義
│   ├── FileMakerMetadataFile.cs        # 定義と値一覧を保存したファイル (デザインのサーバー専用ファイル。デザイナ = FromProject / アプリ = FromDeployedDesign・UpdateAsync で更新)
│   ├── ODataTranslator.cs              # 本体の SQL → OData の要求 (読み出し・集計の計画・書き込みの対象)
│   ├── ODataExecutor.cs                # 読み出し・集計の計画の実行 (値を集める条件の読み替え・要求の分割・メモリでの並び・$apply)
│   ├── FileMakerContainers.cs          # オブジェクトフィールドの列の値 (JSON) の読み解きと、書き込みの本文 (Base64 + 注釈)
│   ├── FileMakerContainerFile.cs       # GetContainerAsync の結果 (FileName・Content)
│   └── FileMakerException.cs
├── Codeer.LowCode.Blazor.Connectors.FileMaker/          # クライアント用パッケージ (Razor クラスライブラリ・net8)。FileMakerContainerField (Design / Data / ランタイム / Component)・FileMakerFieldsInitializer
├── Codeer.LowCode.Blazor.Connectors.FileMaker.Designer/ # デザイナ用 (WPF)。SpecDocs の登録・メタ情報の更新メニュー・デザイナ用の IDbAccessor
│   ├── FileMakerDesignerInitializer.cs # Initialize(env) = SpecDocs の登録・FileMakerFieldsInitializer.Initialize() (ツールボックスに出す) / Setup(env) = Tools のメニュー (メタ情報の更新) / CreateDbAccessor (定義はプロジェクトのサーバー専用ファイルから読む)
│   └── SpecDocs/FileMaker.md           # AI が FileMaker のモジュールを設計するための仕様 (デザイン側のことだけを書く)
├── FileMaker.Mock/                                      # FileMaker の OData API のモック (ASP.NET Core・SQLite のインメモリ)。パッケージにしない
├── Codeer.LowCode.Blazor.Connectors.FileMaker.Test/     # NUnit。HTTP の偽物 (Harness/FakeFileMaker) の単体テストと、モック (TestServer) + 本体の ModuleDataIO の結合テスト (Mock*Test・Harness/MockHarness)
└── Example/                                             # サンプル (パッケージにしない)。動かし方は Docs/Example.md
    ├── LowCodeApp.Designer/         # コネクターを組み込んだデザイナ (WPF・net8)。結線の見本 (App.xaml.cs / DbAccessorFactory.cs)。Design の AppUser のため Extras.Designer も組み込む
    ├── LowCodeApp.Server/ LowCodeApp.Client/ LowCodeApp.Client.Shared/   # Web アプリ (net10)。NetSuite の Example (Starter の Cookie ホストを書き出したもの) と同じ
    │                                # テンプレートとの違い: DataService.cs の FileMakerDbAccessor の 2 行 (定義は FileMakerMetadataFile.FromDeployedDesign)・.Server の ProjectReference・appsettings (Main = SQLite / FileMaker / FileMakerLogin)・パッケージの版 (公開済みの版)
    │                                # FileMaker のアカウントでのログイン: AccountController.LoginFileMaker (/api/account/login_filemaker)・Infrastructure/FileMakerLoginSettings.cs・SystemConfig.FileMakerLogin・
    │                                #   login_options の FileMaker・Client の wwwroot/login.html と login.js (チェックボックス「FileMaker のアカウントでログイン」)
    │                                # FileMaker の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__FileMaker)
    │                                # オブジェクトフィールド: Controllers/FileMakerContainersController.cs (ダウンロード)・DataService.FileMaker・Client.Shared の ProjectReference と AppInfoService / Server の Program.cs の FileMakerFieldsInitializer.Initialize()
    ├── Design/                      # デザインのプロジェクト。Customer (状態 = 値一覧の Enum) / Product (カタログ = オブジェクトフィールドのフィールド) / Order (顧客リンク・リンク越しの会社名での検索と並び・計算フィールド・楽観ロック・論理削除・明細の一覧) / OrderLine / Staff / AuditLog (ROWID・読み取り専用) (FileMaker)・
    │                                # OrderByProduct (明細の項目での検索) / SalesByCustomer (集計 = ModuleAggregator + Extras のクロス集計。上位 5 社 = WithinGroupsOf) / OrderCountScript (スクリプトの実行)・
    │                                # Enums/顧客ステータス.enum.json (値一覧を写したもの)・AppUser (SQLite)・ServerFiles/filemaker.FileMaker.metadata.json (モックの定義と値一覧)
    └── Data/main.sql                # ログインするユーザーの表と admin / admin・FileMaker のアカウントでログインするユーザー (taro・外部ログイン名 = モックのアカウント taro.yamada@example.com)
```

パッケージは 3 つ: サーバーは `.Server`、デザイナは `.Designer` (`.Server` と無印に依存)、クライアントのフィールドは無印 (`Codeer.LowCode.Blazor.Connectors.FileMaker`。core だけに依存)。
`.Server` は無印を参照しない (フィールドの型は名前の文字で見分ける。`FileMakerDbAccessor.ContainerFieldDesignTypeFullName`)。無印はスコープ付き CSS を使わず、ホストに DI 登録を求めない。

## ビルド・テスト

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.FileMaker.Server -m:1
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1
```

テストは `FileMaker.Mock` も参照してビルドする (結合テストはモックの `mock-data.json` を使い、テストごとにモックを作り直す)。結合テストだけ流すなら `--filter "FullyQualifiedName~Mock"`。

`.Designer` と `Example/LowCodeApp.Designer` は WPF なので dotnet CLI ではなく VS の MSBuild でビルドする
(`"C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" <csproj> -restore -m:1 -v:m -p:UseSharedCompilation=false`)。

## 設計: FileMaker を IDbAccessor として見せる (OData API)

本体の `ModuleDataIO` にデータソースごとに処理を差し替える口は無いが、`IDbAccessor` はホストが実装を渡す公開のインターフェース。
FileMaker 用のデータソースだけを横取りするデコレータ (`FileMakerDbAccessor`) にする。**本体への変更は無い。** (NetSuite 版と同じ形)

```
ModuleDataIO (認可・インターセプタ・一覧/保存の組み立て = 本体のまま)
  └─ ModuleDataIOForDb が SQL を組み立てる (FileMaker 用データソースは PostgreSQL 方言)
       └─ FileMakerDbAccessor
            ├─ FileMaker のデータソース → ODataTranslator → FileMakerConnection (OData API)
            └─ それ以外 → 包んだ IDbAccessor (DbAccessor)
```

### なぜ Data API ではなく OData API か (2026-11-16 決定)

調査資料 (`Docs/02`) は Data API (レイアウト単位) を標準に勧めているが、通常のモジュールの土台は OData API にした。理由:

- コネクターに届くのは本体が組んだ SQL。OData は表 (テーブルオカレンス) 単位で、条件 (`$filter` の入れ子の and / or / not・比較・部分一致)・並び・ページ・件数が SQL とほぼ 1 対 1 に写る。
  Data API の検索は「同じ要求の中は AND・要求どうしは OR・除外は別要求」で、入れ子の条件を正確に表せず、文字の一致も単語単位・索引の言語しだいで SQL と意味がずれる
- モジュールの Id に表の主キー (業務キー・UUID) をそのまま使える。Data API の Id は内部の recordId で、既存の外部キー (顧客コードなど) が CLB のリンクにならない・ファイルの移行で変わる
- 要求ごとの Basic 認証で、15 分で切れるセッションとセッション数の上限を管理しなくてよい
- Claris 自身が OData を「外部のツールから表として読み書きする」用途に置いている (BI ツール・Excel)

Data API でしか出来ないもの (レイアウトのポータル・レイアウトに付いた値一覧・modId つきの更新・利用者本人のセッション) は、必要になったときに個別の機能として足す。

### 設定

データソース (本体の DataSources) に書く。`DataSourceType` は `PostgreSQL` と書かせる (本体の enum に FileMaker を足さない。本体は PostgreSQL 方言で SQL を組む)。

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
| `TimeoutSeconds` | 1 要求のタイムアウト (既定 100) |

`Records` に当たる「対象の表の列挙」は置かない。データソース = そのファイルが OData で公開する全部の表 (`$metadata` 1 回で全部取れる)。絞るなら FileMaker のアカウントのアクセス権で絞る。

### 名前の対応

- 表名 (モジュールの DbTable) = OData の EntitySet 名 (テーブルオカレンス名) そのまま
- EntitySet の型は `EntityType` 属性 (名前空間つき。`com.filemaker.odata.<ファイル>.fmp12.<表>_` の形) で引く。型の名前は表名と一致しない (実物は表名に `_` を付けた名前) ので、名前の一致では探さない。名前空間 (か Alias) で引けない型は外す
- 列名 (DbColumn) = フィールド名そのまま (日本語・空白を含む名前もそのまま。本体は識別子を `"..."` で囲んで SQL を組むので通る)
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
- 必須でも列の定義は null 可で見せる (NOT NULL にすると本体が空の値を型の既定値に置き換えて書く。必須は FileMaker が保存時に確かめる)
- 読み取り専用の列: 定義の `IsReadOnly`。判定は `FileMakerTableDefinition.IsReadOnly` の 1 か所。対象は `ROWID` / `ROWMODID` と、注釈
  `com.filemaker.odata.Calculation` / `Summary` / `Global` (`Bool="true"` か Bool 属性なし)・`Org.OData.Core.V1.Computed`・`Org.OData.Core.V1.Permissions` が Read だけ
  (属性の形 `EnumMember="..."` と子要素 `<EnumMember>` の両方) の列。`AutoGenerated` (自動入力)・`VersionID` (修正日時) は読み取り専用にしない (自動入力の値を上書きできるかはファイルの設定しだい)。
  作成で値があればエラー、更新の対象に入っていたらエラー (本体は変わった項目だけを送る)
- 作成の本文に値が null の列は入れない (読み取り専用かどうかに関わらず)。FileMaker の自動入力 (シリアル・UUID・作成日時など) を null で潰さないため

### SQL の読み替え (ODataTranslator)

`GetDataSource` で `DataSourceType.PostgreSQL` を返す。本体が組む形だけを受け付け、それ以外は `FileMakerException` (`NotSupported`) で拒否する (条件を落として続けない)。

| 本体の SQL | FileMaker (OData) |
|---|---|
| `select "t"."c" as "t_c",... from "t" [left join ...] [where ...] [order by ...] [limit N offset M]` | `GET {db}/{t}?$select=...&$filter=...&$orderby=...&$top=N&$skip=M` |
| `select * from "t" where ...` | 同上 (`$select` なし。行のキーは列名)。ただし定義に `ROWID` / `ROWMODID` がある表 (主キーの無い表) は、既定の応答に入らないので全部の列 + `ROWID` を `$select` に書く |
| `select count(*) from "t" [left join ...] [where ...]` | `GET {db}/{t}/$count?$filter=...` (`text/plain` の数字)。要求を分けたとき (下記) は分けて読んだ行を数える |
| 集計 (`AggregateSqlCreator` の SQL。`group by` / 集計関数 / `having` / `select count(*) from (... group by ...) x`) | `GET {db}/{t}?$apply=[filter(...)/]groupby((列,...),aggregate(...))` (下記「集計」) |
| `insert into "t"(...) values(@p0,...) returning "<キー>"` | `POST {db}/{t}` (`Prefer: return=representation`)。キーは応答の本文から読む。本文が無い (204)・本文にキーが無い (`ROWID` は既定の応答に入らない) ときは `Location` (無ければ `OData-EntityId`) の URL を `$select=<キー>` で GET して読む。読めなければ `WriteResultUnknown` (POST は再送しない) |
| `insert into "t" (...) values (..),(..)` (一括) | 1 件ずつ POST。途中で失敗したら、そこまでに作れた件数とキーをエラーに入れる |
| `update "t" set "c"=@p0,... where "<キー>"=@pid0 [and ...]` | `PATCH {db}/{t}(<キー>)` + `If-Match: *` (無いキーへの PATCH で FileMaker が行を作らないように。無ければ 404 / `-1023` → 0 件)。それでも 201 が返ったら「行が作られた」と分かるエラー |
| `delete from "t" where "<キー>"=@pid0 [and ...]` | `DELETE {db}/{t}(<キー>)` (`If-Match` は付けない) |

条件 (where) は構文木に読んで `$filter` にする:

| SQL | $filter |
|---|---|
| `a = @p` / `<>` / `<` / `<=` / `>` / `>=` | `a eq v` / `ne` / `lt` / `le` / `gt` / `ge` |
| `a is null` / `a is not null` | `a eq null` / `a ne null` |
| `a like @p escape @pescape` (本体のパターンは必ず `%文字%`) | `contains(a,'文字')` (エスケープ文字を外した文字)。`%文字%` の形でなければ拒否 |
| `a In(@p0, @p1)` / `a Not In(...)` | `(a eq v0 or a eq v1)` / `not (...)` |
| `(x) and (y)` / `(x) or (y)` / `not (x)` | `(x) and (y)` / `(x) or (y)` / `not (x)` |
| `1=1` / `1=0` | 条件なし / 0 行を返す (要求を送らない)。入れ子の中では畳む (and / or / not の中の定数を消す) |
| 結合先の列の比較 (`"u_1"."c" like ...` など。多段も) | 結合先を条件で読んで結合先の列の値を集め、結合元の列の一致 (`x eq a or x eq b ...`) にする (下記) |
| `exists(select 1 from 子 [left join ...] where (子.列 = 親.列) and (...))` (一覧をまたぐ条件・`ContainsAll` の複数・リンク先の一覧の入れ子) | 子の表を条件で読んで子の列の値を集め、親の列の一致にする (下記) |
| 列どうしの比較 (相関以外)・JSON ノード・`FieldSqlMatchCondition` | 拒否 (未対応) |

- 値はリテラルにして埋める: 文字は `'...'` (`'` は `''`)、数値はそのまま、bool は 1 / 0、DateOnly は `yyyy-MM-dd`、TimeOnly は `HH:mm:ss[.小数秒]`、DateTime は `yyyy-MM-ddTHH:mm:ss[.小数秒]Z` (書き込みの値も同じ書式)。最後にクエリ文字列として URL エンコードする
- 列名・表名が ASCII の英数字と `_` だけでなければ `"..."` で囲む (`$select` / `$filter` / `$orderby`)。URL のパスの表名は URL エンコードだけ
- 並び: `order by "t"."c" desc, ...` → `$orderby=c desc,...`。ページングつきなら最後にキーの列を足す (順序が決まるように)。結合先の列での並びは下記 (メモリで並べる)
- 一覧の封筒は `@odata.context` / `@odata.count` / `@odata.nextLink` と短い `@context` / `@count` / `@nextLink` のどちらも読む (実物の公開応答に短い `@context` がある)。行の中の `@` で始まるキー (`@id` / `@editLink` など) は列にしない
- 数字は JSON の生のトークンから decimal にする (double を経由しない)
- ページングなしの読み出しは nextLink を最後までたどる。`MaxRows` を超えたらエラー
- 結合 (LinkField の表示名。`left join "u" as "u_1" on "t"."x"="u_1"."id"`・多段あり・片側に `CAST(... AS VARCHAR(255))` が付くことがある): OData では結合しない。
  主表を読んだあと、結合ごとに結合元の値を集めて `GET {db}/{u}?$filter=(id eq a or id eq b ...)&$select=...` で読み (値は 50 個ずつ。読む行は合わせて `MaxRows` まで・超えたらエラー)、メモリで突き合わせる。
  親の結合を先に処理する (多段)。結合先に同じ値の行が複数あれば最初の 1 行。結合元が null の行は結合先の列が null
- 結果: 本体が付けた別名 (`"t_c"`・結合は `"u_1_c"`) をキーに、列の種類に合わせた .NET の型で返す (本体は別名の大文字・小文字まで一致で探す)。値が null のキーは null を入れる

Id のほかに条件 (楽観ロック・論理削除) が付いた更新・削除は、条件に合う行があるかを先に `{t}/$count?$filter=...` で確かめてから、キー指定で書く (確かめてから書くまでの間は防げない)。
`$filter` つきの PATCH / DELETE と `fmodata.affected_rows` は使わない (存在は公式に書かれているが、判定から保存までが原子的か・件数が必ず返るかが確かめられていない。`Docs/05` の C24 / C25・付録 2 の P3)。

#### 別の表を読んで値を集める条件 (結合先の列・一覧をまたぐ条件)

FileMaker の OData で結合先・子の表の列を条件に書く方法は、$expand の中の並びと絞り込みだけで、親を絞る・親を並べるのは確かめられていない (`Docs/05` E39)。
SQL の意味を保ったまま、別の表を先に読んで値を集め、主表の一致の条件に置き換える。

- 構文木: 結合先の列の比較・exists は「真になる行の条件」と「偽になる行の条件」を別に持つ (`TriNode`)。`not` の中では偽の側を使う (SQL の 3 値の論理と同じ結果にする)。
  主表の比較は今までどおり `not` をそのまま書く
- 結合先の列の比較 (別名 A の列) は、結合ごとに主表まで持ち上げる (`LiftJoined`): 真 = 結合先を「比較が真」で読んで集めた値に結合元が一致、偽 = 「比較が偽」(列が空でない and not 比較) で読んで集めた値に一致。
  結合先が無い行 (結合元が空・相手が無い) は比較の値が unknown なので、どちらにも入らない。`is null` だけは結合先が無い行も真 (「値のある結合先」に一致しない行 = `not (一致)`。結合元が空の行も真)。`<>` は結合先では `ne null` を足す (OData の ne が空の行を真にしても SQL と同じにする)
- exists: `where` の and の位置にある相関 (子の主表の列 = 1 つ外の select の主表の列) を 1 つだけ受け付ける。真 = 子の表を残りの条件で読んで子の列の値を集め、親の列が一致。偽 = 一致しない (親の列が空なら exists は偽 = not exists は真)。
  相関が無い・2 つ以上・or / not の中・`=` 以外・結合先を経由する・1 つ外より外を指す相関は拒否
- 集めた値との一致 (`InSetNode` / `ValuesNode`) は真か偽 (unknown にならない): 列が空の行は偽、その `not` は列が空の行も真 (結合先が無い行の `is null`・not exists の SQL の意味)。
  `$filter` には `not` を「(x eq null) or not ((x eq a) or ...)」と空の行を明示して書く (FileMaker の `not` が空の行を返すかに頼らない)。一致そのものは `(x eq a) or ...` で、空の行は返らない。
  要求の経路 (1 回・分割)・集計の `$apply` の filter・メモリでの評価が同じ意味になる
- 実行 (`ODataExecutor.ResolveAsync`): 値を集める条件 (`InSetNode`) を、集めた値 (`ValuesNode`) にして畳み直し、`not` を集めた値との一致の直前まで押し下げる
  (`PushNotToValues`。ド・モルガン。集めた値を含まない主表の比較の `not` は本体が書いたまま)。集めた値が無ければ偽 (要求を送らない)。
  値は列の種類のリテラルにする (数字の列に文字の値など、書けない値は一致しない)。値を集める読み出しも `MaxRows` まで (超えたらエラー)
- 1 回の要求に入れる値と比較の数は 50 (`JoinBatchSize`。結合先の読み出しと同じ。一致の `not` は空の行の比較も 1 つ数える)。超えたら (`ReadFilteredAsync`)、and でつながる条件ごとに:
  集めた値を含まない条件 (主表の比較) と、集めた値を含む条件のうち収まるもの (値の少ない順) は要求に書く。残りの条件は読んだ行をメモリで評価し、
  要求にはその条件の一致を「真」に緩めた条件 (主表の比較だけ) を書いて読む行を絞る。残りの条件の中の主表の比較の真偽は「その比較 and 要求の条件」でキーを読んで知る
  (比較ごとに 1 回。FileMaker の比較の意味のまま・メモリで比較を評価しない)。要求に書いた条件に読む行を絞る一致が無ければ、残りの条件のうち値の少ない「一致 (と主表の比較) の or」を 1 つ選び、
  一致の値を組に分けて要求に書く (組ごとに 1 回 + or の中の主表の比較で 1 回)。
  要求の数は (組の数) × (1 + 残りの条件の中の主表の比較の数) まで (条件の大きさに比例。一致の真・偽で分けて再帰すると、値の多い条件の数だけ要求が倍になるので、その形にはしない)。
  分けた結果はキーで重ねを除き、合わせて `MaxRows` を超えたらエラー (緩めた条件で読む行も `MaxRows` まで)
- 要求を分けた一覧は、条件に合う行を全部読んでメモリで並べてページを切る (`$orderby` / `$top` を付けない)。件数も分けて読んだ行を数える (`$count` と同じ数になる)
- メモリでの値の一致は `KeyText` (値の文字) の完全一致。FileMaker の `eq` (大文字・小文字の扱いなど) と違いうる (実物で未確認)

#### 結合先の列での並び

$expand 先の並びは使わない。条件に合う主表の行を全部読み (`MaxRows` まで。超えたらエラー)、結合してからメモリで並べ、ページを切る。
並びの最後にキーの列 (昇順) を足す。空の値は昇順で先・降順で後 (モックの SQLite と同じ。実物の FileMaker の並びと同じかは未確認)。文字は序数で比べる (FileMaker の言語ごとの並びとは違いうる)。件数は今までどおり `$count`。

#### 集計 (`$apply`)

本体の `ModuleDataIO.AggregateAsync` が組む SQL (`AggregateSqlCreator`) を集計の計画 (`ODataAggregate`) に読み、`$apply` にする。
公式の集計関数 (22.0.1 以降: sum / min / max / average / countdistinct。`Docs/05` E38) と filter / groupby だけを使う。

- 受け付ける項目: 軸の列 (`as "g0"`)・空値の印 (`case when 軸 is null then 1 else 0 end`)・候補の順 (`case 軸 when '..' then 0 ... else n end`)・表示名 (`min(結合先の列)`)・
  `count(*)` / `count(distinct 列)` / `sum` / `avg` / `min` / `max`。`having 集計値 演算子 数値 [and ...]`・`order by 別名`・`limit / offset`・グループの数を数える `select count(*) from (...) x`
- 行数 (`count(*)`) は `countdistinct(キーの列)` で数える。キーは重ならず空でないので行数と同じ。`$count` (`aggregate($count as n)`) は公式の一覧に無く形が確かめられていないので使わない
- 結合先の列 (軸・最小・最大) は、主表の結合元の列でも細かく `groupby` してから、結合先を読み (値は 50 個ずつ)、メモリでまとめ直す (件数・合計は足す・最小・最大はその中の最小・最大)。
- まとめ直しが要るときの平均・重複なしの件数 (細かい集計からは出せない)、結合先の列の合計・平均・重複なしの件数 (SQL では主表の行ごとに数える)、複合キーの表 (キーの列 1 つで数えられない)、
  1 回の要求に書けない条件は、行を読んでメモリで集計する (`MaxRows` まで。超えたらエラー)
- 集計後の絞り込み・並び・上限・グループの数はメモリで行う (並びの空の値は PostgreSQL と同じく昇順で後・降順で先。本体の SQL はそのつもりで組まれている)
- 軸なしの集計は行が無くても 1 行 (件数 0・ほかは null)。軸が空の行は空の軸のグループになる
- 応答の形は実物で未確認 (E38)。行の別名のキーをそのまま読み、数値は JSON の数値でも数値の文字でも読む。読めなければ `FileMakerException`
- 日付を期間に丸める軸 (本体の `DateGroup`。`SqlParts.DateBucket` の PostgreSQL の式 `date_trunc('hour'|'day'|'week'|'month', C)` / `(date_trunc('quarter'|'year', S)[ + interval 'F months'])`、
  C = 列 か (列 + interval 'N minutes')、S = C か (C - interval 'F months')) だけ受け付ける (`ReadGroupKey`。丸める列は日付・日時だけ)。ほかの日付の関数・違う形は拒否。
  FileMaker の OData の集計に日付の関数が無いので、丸める前の列で細かく `groupby` してメモリで丸めてまとめ直す (`ODataExecutor.Truncate` = PostgreSQL の date_trunc と同じ。
  日付は 0:00 の日時として丸め、週は月曜・年と四半期は年度の月だけずらして丸めて戻す)。鍵の型 (時 = 日時・ほか = 日付) は本体が決める。
  平均・重複なしの件数はまとめ直せないので行を読んでメモリで集計する。行を選ぶ定義の突き合わせの列も同じ式で読む。
  件数・合計・最小・最大でも `$apply` の応答の行は「丸める前の日付 (日時) の値 × ほかの細かく分ける列」の組の数で、`ReadApplyAsync` が `MaxRows` まで読む (超えたらエラー)。
  タイムスタンプの列はほぼレコード数になる (利用者向けには `Docs/FileMaker.md`・SpecDocs に書いてある)
- 行を選ぶ定義 (`WithinGroupsOf`。結合の最後の `inner join (同じ表の集計) 別名 on (列 = 別名."gN" or (列 is null and 別名."gN" is null)) and ...` / `on 1=1`。
  Extras のクロス集計が、2 つの軸で上位・集計後の絞り込みがあるときに作る): 選ぶ集計を先に実行して軸の値の組を集め (0 行なら何も選ばない)、本体の集計は突き合わせる列でも細かく分けて集計し、
  組が一致する細かいグループだけをメモリでまとめ直す。細かく分けるので、平均・重複なしの件数は行を読んでメモリで集計する。行数を数える `select count(*) from ... inner join (...)` も受け付ける。
  入れ子 (選ぶ集計にさらに行を選ぶ定義)・別の表の集計で選ぶものは拒否

本体が組む SQL の形が変わるとここが壊れる。テストは本体の `ModuleDataIO` を実際に通す (本体のパッケージを上げたらこのテストで確かめる)。

### 接続 (FileMakerConnection)

- 長生きのオブジェクト (HttpClient・定義を持つ)。`FromDataSources` は設定が同じなら同じ接続を返す。`FileMakerDbAccessor` は要求ごとに作ってよい
- 認証: 要求ごとに `Authorization: Basic` (セッションは無い)
- リダイレクト (3xx) には従わず `InvalidRequest` にする (書き込みが GET に化ける・本文が別のホストへ送られるため)。書き込みの成功は想定のステータスだけ (作成 201/200/204・更新 200/204・削除 200/204。ほかの 2xx は `WriteResultUnknown`。更新の 201 は行が作られたと分かるエラー)
- サーバーが返した URL (nextLink・作成の Location) は、相対なら要求した URL に対して解決し、同じ scheme / host / port で `{db}` の下にあるときだけ、認証を付けて GET する (組み直さない・二重にエンコードしない)。それ以外の nextLink はエラー、Location は使わない (キーが読めなければ `WriteResultUnknown`)
- 件数 (`/$count`) は `text/plain` の数字として読む。数字でなければ `Unknown`
- 定義: アクセサに `FileMakerMetadataFile` を渡せばそのファイルから読む (下の「定義のファイル」)。渡さなければ `GET {db}/$metadata` を 1 回読んでプロセスの間持つ
- 再試行: 読み出しは 429 / 502 / 503 / 504 / 通信失敗を 3 回まで。書き込みは再試行しない。書き込みを送ったあとの通信失敗・タイムアウト・5xx は `WriteResultUnknown` (実行されたか分からない)
- エラー: `FileMakerException` (`Kind`: Authentication / NotFound / InvalidRequest / NotSupported / ServiceUnavailable / WriteResultUnknown / Unknown)。応答の `error.code` (文字のまま。`-1023` のような負の値もある) / `error.message` を入れる。JSON でないエラーの応答も `FileMakerException` にする。パスワード・接続文字列は入れない

### 定義のファイル (FileMakerMetadataFile)

- 表と列の定義・値一覧を、デザインのプロジェクトのサーバー専用ファイル `ServerFiles/filemaker.<データソース名>.metadata.json` に置く (本体の `DesignDataFileManager` の ServerFiles。
  デザインと一緒に App.zip で配られ、画面へは送られない)。デザイナとアプリが同じファイルを読み、どちらも動いている間に `$metadata` を取りに行かない
- ファイル名のデータソース名は、文字 (`char.IsLetterOrDigit`。日本語なども残す)・`_`・`-`・`.` 以外を `_` にする (OS に依らない)
- `FromProject(projectDirectory)` = デザイナ (`ReadProjectServerFile`。毎回読み、中身が変わっていれば読み直す)。
  `FromDeployedDesign(designFileDirectory)` = アプリ (`GetServerFile`。App.zip の更新日時と大きさが変わったときだけ zip を開く = デプロイし直せば次の要求から新しい定義・再起動不要)
- ファイルが無ければ表は無い (デザイナに FileMaker の表が出ない・アプリはモジュールの表が無いエラー)。ファイルに無い表は `NotFound` で「メタ情報を更新して (デプロイし直して)」と案内する
- 更新 (`UpdateAsync(connection, projectDirectory)`。Tools > FileMaker のメタ情報を更新): FileMaker から読み、書く内容を読み直して確かめてから `WriteProjectServerFile` で置き換える
  (途中で失敗しても前のファイルが残る)・同じファイルの更新は直列にする。読んだ定義は差し替えるだけで書き換えない (並行して読む要求がある)

### 値一覧 (2026-11-16 決定)

- **取り込みはメタ情報の更新のときだけ。** `FileMakerMetadataFile.UpdateAsync` が `FileMaker_ValueLists` (一覧) と `FileMaker_ValueList_<名前>` (値。`FirstValues` / `SecondValues`) を読み、
  ファイルの `ValueLists` (名前・値・表示) と列の `ValueList` (`$metadata` の注釈 `com.filemaker.odata.EnumType` の値そのまま。属性の形と `<String>` の子要素の両方) に書く
- 一覧の表が NotFound / Authentication / InvalidRequest なら値一覧なしで更新を続ける (値一覧を公開しない版・権限なし)。値一覧 1 つの表が同じ失敗なら、その値一覧だけ除く。ほかの失敗 (5xx など) は更新の失敗 (前のファイルが残る)
- **画面へは Enum の定義に写す (SpecDocs で AI に指示)。** SelectField の `EnumName`。理由: 本体の Enum は 値 ≠ 表示・カンマを含む値を扱える。値一覧のシステムの表はキーが無く応答の形も実物で未確認なので、
  画面のたびに読むモジュールにしない (フィールドごとの実行時の読み出しを増やさない)。列の `ValueList` と値一覧の名前を推し量って結ばない (合わなければ人に聞く)
- 実行時 (アプリ) は値一覧を読まない

### スクリプトの実行 (2026-11-16 決定)

- **ExecuteSqlField のストアドプロシージャ (`CommandType = StoredProcedure`・`CommandText` = スクリプト名) を FileMaker のスクリプトにする。** 公開のスクリプト API は足さない (呼ぶ側が無い)。
  `FileMakerDbAccessor.ExecuteSqlCommandAsync` → `FileMakerConnection.RunScriptAsync` → `POST {db}/Script.{名前}` (名前は URL エンコード)
- 引数: 入力 (Input / InputOutput) が 0 個なら本文なし、1 個なら `{"scriptParameterValue": その値}` (null は `""`)、2 個以上なら `{"scriptParameterValue": {"名前": 値, ...}}`。値は文字・数値 (bool は 1 / 0)・日付時刻は KeyText の文字
- 結果: 200 のときだけ成功。`scriptResult.code` (数値でも数字の文字でも読む) と `resultParameter`。HTTP の結果とスクリプトの結果を分ける。code ≠ 0 は `FileMakerException` (InvalidRequest・ErrorCode = code・メッセージに resultParameter)。
  ReturnValue (Reader 以外) と出力のパラメータ (Output / InputOutput / ReturnValue) に resultParameter を入れる
- 送り直さない (書き込みと同じ)。送ったあとの通信失敗・5xx・想定外の応答は `WriteResultUnknown`。SQL (`CommandType = Sql`) は拒否
- 本体の口: `ExecuteSqlFieldDataIO` が `IDbAccessor.ExecuteSqlCommandAsync` を呼ぶ。表を持たないモジュールの Standalone は保存に追加・更新・削除が無いときに走る (`ModuleDataIO` の保存)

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
- **読む**: 一覧・詳細で中身もファイルの有無も読まない。`$select` に書かず (`select *` の ROWID の経路でも外す)、値はいつも `{}` (= 有無は分からない)。
  理由: 公式資料では既定の応答にオブジェクトは入らず (`$select` に書いたときの応答の形は資料に無い。第三者 fm-odata-client は「クエリでは返らない」)、有無を軽く知る手段も資料に無い。
  `$value` を行ごとに読むと N+1。名前を一覧に出したいときは FileMaker 側に `GetContainerAttribute ( フィールド ; "filename" )` の計算フィールドを作って TextField で出す (文書に案内)
- **書く値** (クライアントの値 = JSON の文字。`FileMakerContainers`):
  `{"Name","ContentType"?,"Base64"}` = 差し替え / `{"Deleted":true}` = 消す / それ以外 (`{}`・null・`""`・`{"HasFile":...}` = 読み直さない保存の後の状態) = 送らない。
  送るのは Name・ContentType・Base64 だけ。形が不正 (JSON のオブジェクトでない・Name が無い・Base64 が読めない・空の Base64・Base64 と Deleted の両方) なら `InvalidRequest` (要求を送らない)
- **書き込みの要求**: ほかの列と同じ PATCH / POST の JSON に入れる。差し替え = `"F": Base64`・`"F@com.filemaker.odata.Filename": 名前`・(種類があれば) `"F@com.filemaker.odata.ContentType": 種類`
  (公式「Create a record with a file in a container field」「Update ... Base64」。種類が無ければ注釈を付けず、FileMaker がデータの先頭から推し量る)。
  消す = `"F": null` (第三者 fsans/fms-odata-spec 07-containers が根拠。公式に削除の書き方は無い)。作成では消すものが無いので差し替えだけ送る。
  1 要求なので順番・途中失敗の問題は無い。送る列が無くなった更新 (オブジェクトの値が送らないものだけ) は PATCH を送らず、where に合う行の数で 1 / 0 を返す。
  バイト列の `PATCH T(key)/F` (公式。画像と PDF だけ) は使わない (ほかの列と 1 要求にできない・種類が限られる)
- **条件・並び・集計・結合**: オブジェクトの列を使うと `FileMakerException` (`ODataTranslator.CheckColumn`。許すのは一覧の結果の列だけ)
- **ダウンロード**: `FileMakerDbAccessor.GetContainerAsync(io, designData, module, id, field)` → `FileMakerContainerFile?`。
  手順 = モジュールがこのアクセサの FileMaker のデータソース・フィールドの型名が `FileMakerContainerFieldDesign`・DbColumn がオブジェクトの列・Id のフィールドがキーの列 (1 列) →
  `io.GetListAsync` (Id の一致・そのフィールドだけ。モジュール・行・フィールドの権限と論理削除が効く。読めないフィールドはデータから外れる) →
  本体が読んだ行の Id から書き込みと同じキー (`KeyLiteral`。ROWID の表も同じ書き方) を作り `GET {表}(キー)/{F}/$value` (`Accept: */*`。読み出しなので再試行) → 中身が空でなければ名前と中身。
  満たせなければ null (理由は区別しない・例外にしない)。名前は応答の Content-Disposition (返るかは資料に無い)、無ければ「列名 + Content-Type から決めた拡張子」(png / jpg / gif / tif / pdf)。
  404・204・0 バイトはファイルなし。Controller はライブラリに持たせない (Example の `FileMakerContainersController`: `[Authorize]`・GET・`application/octet-stream` + `attachment` + nosniff・ファイル名の安全化)
- **画面のフィールド** (`FileMakerContainerField`): 名前 (分かるときだけ) かダウンロードのリンク・ファイルを選んで差し替え・選んだものの取り消し・消す印を付ける / 外す。
  リンクは保存済みのレコードで、差し替え・消す印が無く、無いと分かっていないとき (有無が分からないときも出す。無ければ 404)。`<a download>` にする (付けないと Blazor が画面の移動にする)。
  一覧の行は分かっているときの名前だけ。検索の部品なし・スクリプトに値を出さない・変更が無ければ送らない・`AcceptChanges` で `{"HasFile":true,"Name":...}` / `{"HasFile":false}` にして `NotifyStateChanged` (本体の読み直さない保存はほかのフィールドを描き直さないので、呼ばないと「未保存」の印が残る)。
  空のファイル (0 バイト) は `SetFileAsync` が入力エラーにして入れない (前の値のまま)。
  必須は「無いと分かっている」(新しいレコード・消す印・`HasFile:false`) ときだけ止める。上限 (`MaxFileSizeMB`・既定 10) は画面での確認だけ (サーバーは大きさを確かめない)。
  `IConfirmCopyFieldDesign.NeedCopy => false` (コピーで写さない)。ダウンロードの URL は `FileMakerContainerFieldDesign.DownloadUrl` (`api/filemaker/containers/download?module&id&field`)
- **モックの根拠**: 既定の応答に入れない = 公式 (container と summary 以外を返す)。`$select` / `$filter` / `$orderby` / `$apply` に書くと 400 = 資料に形が無いので通さない (コネクターは書かない)。
  `$value` = 公式 (保存した種類の Content-Type で中身)。Content-Disposition は付けない = 資料に無い。空は 204 = OData v4 の規格 (値が null の `$value`)。
  `Accept: application/octet-stream` だけなら中身でなく名前を text/plain = 第三者の報告。JSON の Base64 と注釈 = 公式。注釈の無い名前は `Untitled.png` = 第三者。
  種類は先頭バイトから推し量る (PNG・JPEG・GIF・TIFF・PDF・ほかは octet-stream) = 公式。null で消す = 第三者。`""`・読めない Base64・知らない注釈・値の無い注釈は 400 = 資料に無いので通さない。
  オブジェクトの型は `Edm.Binary` = Docs/05 A02 (22.0.2 の公開 XML。版により `Edm.Stream`)

### モック (FileMaker.Mock)

OData API のうちコネクターが使う部分を SQLite のインメモリで動かす: `GET /fmi/odata/v4/{db}/$metadata` (EDMX)、
`GET /fmi/odata/v4/{db}/{table}` (`$filter` / `$select` / `$orderby` / `$top` / `$skip` / `$count=true`・`@odata.nextLink`)、
`GET /fmi/odata/v4/{db}/{table}?$apply=` (コネクターが送る形だけ: `[filter(...)/]groupby((...),aggregate(...))` / `aggregate(...)`。関数は sum / min / max / average / countdistinct。ほかの $ オプションと一緒は 400)、`GET {table}/$count`、`{table}(キー)` / `{table}(ROWID=n)` の `GET` / `PATCH` / `DELETE`、`POST`、Basic 認証。
実物の形に寄せてある: `$metadata` の型名は `<表>_`・主キーの無い表は Key を書かない・`ROWID` / `ROWMODID` は Property に並べず既定の応答にも入れない (`$select` すれば返る。ROWMODID は更新で増える)・
`return=minimal` の作成は 204 + `Location: {table}(ROWID=n)`・無いキーへの PATCH は If-Match なしなら 201 で行を作り、`If-Match: *` なら 404 / `-1023`。
ほかに、値一覧のシステムの表 (`FileMaker_ValueLists` / `FileMaker_ValueList_<名前>`・`PublishValueLists = false` で 404)・`$metadata` の `EnumType` 注釈・スクリプト (`POST {db}/Script.<名前>`。
`scripts` の action = result / echo / identity / error / count。無いスクリプトは 404 / `104`)・2 つ目以降のアカウント (`accounts`。違えば 401)。
オブジェクトフィールド (`type: container`・`Edm.Binary`): 既定の応答に入れず、`$select` / `$filter` / `$orderby` / `$apply` は 400・`GET {table}(キー)/{F}/$value`・作成 / 更新の JSON の Base64 と注釈 (根拠は上の「オブジェクトフィールド」)。
定義と初期データは `mock-data.json` (架空のサンプル)。コネクターが送らない構文は 400 で拒否する (通ってしまうと実物で落ちる形に気付けない)。
実物と違う点は `Docs/FileMakerMock.md` に書く。

## 決めてあること (2026-11-16)

- **通常のモジュールは OData API。** 理由は上記
- **`DataSourceType` は `PostgreSQL` と書かせる。** 本体の enum に FileMaker を足さない
- **対象の表を設定で列挙しない。** ファイルが公開する表の全部
- **保存はデータソースごとに確定する。** FileMaker への書き込みは 1 件ごとに確定し、トランザクションに入らない・ロールバックで戻らない。DB と混ざる保存も拒否しない (NetSuite 版と同じ理由)
- **連携用のアカウント 1 つでつなぐ。** 利用者ごとの認可は CLB (モジュールの権限) が担保する
- **OptimisticLockingField は「先に確かめてからキー指定で書く」。** `$filter` つきの PATCH は存在するが、原子性と件数の返り方を実物で確かめるまで使わない (`Docs/05` 付録 2 の P3)
- **結合先の列での条件・一覧をまたぐ条件 (exists) は、別の表を先に読んで値を集め、主表の一致の条件にする。** $expand で親を絞る・並べる形は実物で確かめられていないので使わない。
  受け付けない形は拒否する (黙って別の結果を返さない)
- **結合先の列での並びは、条件に合う行を全部読んでメモリで並べる** (`MaxRows` まで)
- **1 回の要求に入らない数の値は、収まる条件だけを要求に書き (値の多い一致は組に分ける)、残りの条件は読んだ行をメモリで評価して、メモリで重ね・並べ・ページを切る。** 要求の数は条件の大きさに比例する程度に収める。黙って切り捨てない (`MaxRows` を超えたらエラー)
- **集めた値との一致の `not` は、空の行を `$filter` に明示して書く。** FileMaker の `not` が空の行をどう扱うかに頼らない (上記)
- **集計は `$apply` (公式の関数だけ)。行数は `countdistinct(キー)`。** 日付の期間の軸は日付ごとに集計してメモリで丸めてまとめ直す (本体が DB で集計したときと同じ値・型・並び)。$apply で書けない集計は行を読んでメモリで集計する
- **表の定義はデザインのサーバー専用ファイルから読む。** 実行時に `$metadata` を取りに行かない。ファイルに無い表はエラー (メタ情報の更新とデプロイし直しを案内する)
- **日付の列と日時の値の比較は PostgreSQL と同じ意味にする** (日付を 0:00 の日時として比べる。時刻のある日時と等しい = 空でない行は偽・空の行は unknown (`TriNode(真 = 行なし, 偽 = 列 ne null)`)。
  なので `<>`・`not (=)`・`Not In` は空でない行だけ、`=`・`not (<>)` は 0 行。より大きい / 以上 = 翌日から・より小さい / 以下 = その日まで。
  日時の列と日付の値は値を 0:00 の日時に。集めた値の突き合わせ・結合 (`ReadJoinAsync`) の突き合わせも結合先・当てる列の種類に寄せる = `ODataTranslator.NormalizeFor`)
- **Starter (ホストのテンプレート) には組み込まない。** 使うアプリが 2 行足す
- **値一覧はメタ情報の更新で取り込み、Enum の定義に写す。** 画面のたびに FileMaker から読まない (上記)
- **スクリプトは ExecuteSqlField のストアドプロシージャ。** 送り直さない (上記)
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

## 未検証・未実装 (2026-11-16 時点)

**実物の FileMaker Server には一度もつないでいない。** テストは HTTP の偽物とモックが相手。
`Docs/04_research_request.md` の質問への回答が `Docs/05_filemaker_odata_research_results.md` (公式資料・公開された応答と XML・第三者の検証。実機の測定は 0 件)。

裏が取れた前提 (`Docs/05` で「前提どおり」):

- `$select=ROWID,ROWMODID` で ROWID / ROWMODID を読める (B19)。文字・数字のキーの書き方 `T('x')` / `T(1)` と `T(ROWID=n)` の形 (C23)
- `$count=true` の件数は `$filter` のあと・`$top` / `$skip` の前 (B16)。1 回の上限は 10,000 行で、超えると続きのリンクを返す (B17)
- エラーの封筒は `{"error":{"code","message"}}` (D37)。スクリプトトリガは OData では動かない (C29)

違ったので直した前提:

- `$metadata`: 型名は表名と一致しない (`<表>_`)・`<Key>` の無い型がある・ROWID / ROWMODID は Property に無い (A03) → `EntityType` 属性で型を引き、`<Key>` の無い表に ROWID を足す。`select *` でも ROWID を `$select` に書く
- 読み取り専用の注釈: `Org.OData.Core.V1.Computed` だけでなく `Calculation` / `Summary` / `Global` / `Permissions` (Read) (A04) → 判定を 1 か所にまとめた
- 一覧の封筒は短い `@context` もある (B09) → 両方を読む
- 作成の応答は本文が無い (204) ことがあり、Location は主キーのある表でも `(ROWID=n)` になりうる (C21) → Location を読み直してキーを得る。null の列は送らない
- 無いキーへの PATCH は 201 で行を作る (C22) → `If-Match: *` を付ける
- 件数だけなら `{t}/$count` (B16) → 件数と楽観ロック前の確認をこの口にした

まだ実物で確かめる必要があるもの (`Docs/05` 付録 2 の試験):

- **P1 メタデータと読み出し**: 実物の `$metadata` 全文 (注釈の綴り・Nullable・Key の選ばれ方)、日本語・空白・引用符の名前、空欄・負の小数・桁の多い数字・タイムスタンプの時差、件数と nextLink の実際の綴り (長い名前か短い名前か・絶対 / 相対)、`eq null` / `ne` / `not` が返す行、大文字小文字・全角半角・かなの比較
- **P2 作成・更新**: `Prefer` なし / minimal / representation の応答と Location・OData-EntityId、無いキー・あるキーへの PATCH (`If-Match: *` あり / なし)、null と `""` での空欄化、計算・集計・ROWID を送ったときの応答、検証エラーの `error.code`
- **P3 件数・同時更新**: `$filter` つき PATCH / DELETE の原子性と `fmodata.affected_rows`、ROWMODID・ETag での版の一致 (今は楽観ロックを先に確かめるだけにしている)
- **P4 ロック・エラー・再送**: FileMaker Pro で編集中の行への書き込み、連動削除、成功の応答だけが失われたときの作成 (今は `WriteResultUnknown` にして再送しない)
- **P5 認証と拡張**: 誤ったパスワード・fmodata の権限なし・ファイルを閉じた状態の応答、FileMaker Cloud、関連・値一覧・オブジェクト
- **オブジェクトフィールド (2026-11-20 実装)**: `$metadata` の型 (`Edm.Binary` か `Edm.Stream` か)、既定の応答に本当に入らないか (入るなら何が入るか)、
  JSON の PATCH / POST の Base64 と注釈 (`F@com.filemaker.odata.Filename` / `ContentType`) が通るか・画像と PDF 以外 (テキスト・Office など) を受け付けるか・注釈の無いときの名前、
  `"F": null` で消えるか (公式資料に削除の書き方は無い)、`$value` の Content-Type・Content-Disposition (名前が返るか)・空のフィールドの応答 (204 / 404 / 0 バイトの 200 のどれか)・`Accept: */*` で中身が返るか、
  大きいファイル (Base64 で本文が大きくなる。FileMaker Server・リバースプロキシの本文の上限)、外部保存 (外部ストレージ) のオブジェクト・参照で保存したオブジェクトの `$value`
- **集計 (`$apply`)**: `filter(...)/groupby(...)` の書き方が通るか (変換の連結・`"..."` で囲んだ名前を groupby に書けるか)、`countdistinct` をキーの列 (ROWID を含む) に使えるか、
  空の軸 (null) のグループが返るか、行の無い `aggregate(...)` の応答 (0 行か 1 行か)、合計・平均の値が数値か文字か・桁、`average` の綴り、行の別名のキーの形 (E38)、集計に件数の上限 (10,000 行) が掛かるか・続きのリンクが付くか、文字の軸の大文字・小文字がまとめられるか、日付・タイムスタンプの列で groupby したときの軸の値の書式 (読み出しと同じ `yyyy-MM-dd` / `yyyy-MM-ddTHH:mm:ss` か。日付の期間の軸はこれを丸める)、日付の列を `gt` / `le` で日付のリテラルと比べる意味
- **値を集める条件・要求の分割**: `(x eq a) or (x eq b) ...` を 50 個並べた $filter が通るか (URL の長さ・OR の数の上限。B20)、FileMaker の `eq` の大文字・小文字の扱い (メモリでの一致は完全一致なので、要求を分けたときだけ結果が変わりうる)、
  主表の比較の `not` が空の行を返すか (B13)。集めた値との一致の `not` は空の行を明示して書くので、FileMaker の `not` の空の扱いに頼らない
- **メモリでの並び**: FileMaker の `$orderby` での空の値の位置・文字の並び (言語ごとの照合) とメモリの並び (空は昇順で先・文字は序数) の違い。結合先の列で並べたとき・要求を分けたときだけメモリで並べる
- **行を選ぶ集計 (`WithinGroupsOf`)**: 選ぶ集計の軸の値とメモリでの組の一致 (`KeyText` の完全一致。FileMaker の groupby が大文字・小文字・全角半角をまとめるなら、組が一致しなくなる)
- **値一覧 (E41)**: `$metadata` の `com.filemaker.odata.EnumType` の値の形 (値一覧の名前そのままか・名前空間などが付くか・`ValueListName` と一致するか)、
  システムの表 `FileMaker_ValueLists` / `FileMaker_ValueList_<名前>` の名前・列 (`ValueListName` / `FirstValues` / `SecondValues`)・キーの有無・ページング、
  値一覧の名前に空白・日本語・記号があるときの URL のパスの書き方 (いまは URL エンコードだけ)、値一覧を読む権限が無いときの応答 (401 / 403 / 404 のどれか)、
  別のフィールドの値を使う値一覧・2 つ目のフィールドだけを表示する値一覧の行の形、値一覧を公開しない版の応答
- **スクリプト (E42)**: スクリプトがエラーで終わったときの HTTP のステータス (200 か 4xx か)、`scriptResult.code` の型 (数値か文字か)、`resultParameter` の型 (いつも文字か・数値や JSON のまま返るか)、
  無いスクリプトの応答 (404 と `104` か)、引数に JSON のオブジェクトを渡したときに Get ( ScriptParameter ) が受け取る文字の形、スクリプト名の特殊文字・日本語の URL の書き方、
  スクリプトの実行時間とタイムアウト (`TimeoutSeconds`)、`fmodata` の権限だけでスクリプトを実行できるか (「スクリプトの実行」の権限が別に要るか)
- **アカウントの確認 (E43)**: 誤ったパスワード・存在しないアカウント・`fmodata` の権限が無いアカウントに `GET {db}` が返すステータス (401 か 403 か)、
  ゲストアカウントが有効なファイルで誤ったパスワードが通ってしまわないか、空のパスワードのアカウント (コネクターは送らずに拒否する)、アカウント名の大文字・小文字の扱い、
  失敗が続いたときに FileMaker Server がアカウントをロックするか、identityScript の Get ( AccountName ) と Get ( AccountPrivilegeSetName ) / Get ( CurrentPrivilegeSetName ) が返す値

未実装 (コネクターが未対応なだけで、FileMaker の制限ではないもの):

- オブジェクトフィールドを FileField・ImageField に結ぶこと (上記。専用のフィールドで扱う)・一覧でのファイル名の表示 (計算フィールドで代わりにする)・ポータル (Data API)・繰り返しフィールドの 2 つ目以降
- 利用者本人の権限での接続・FileMaker Cloud (Claris ID)・OAuth
