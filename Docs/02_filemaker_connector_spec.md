# Codeer.LowCode.Blazor.Connectors.FileMaker 仕様案

API調査　2026-11-15　／　公開実装を反映した改訂　2026-11-16　／　対象読者　CLB本体・Designer・Starter・コネクターの実装担当者  
関連資料　[FileMaker接続API調査](01_filemaker_api_inventory.md) · [Admin API全操作表](03_filemaker_admin_api_matrix.md) · [NetSuite版の独立レビュー](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/main/Docs/07_connector_review.md)

## 1. 目指す操作感

**Designerで既存FileMakerのレイアウトを選ぶと、その項目・値一覧・明細ポータルからCLB Moduleの定義案ができる。** 実行時はCLBアプリの通常の一覧・検索・詳細・保存を使う。HTTP要求の組み立てはServer側に集約する。FileMakerの既存設定をCLBで一から入力する作業を減らすことが目的である。以下のクラス分割・設定名・段階は仕様提案。本体に実装済みのインターフェース名を意味しない。[S01][S01] [S02][S02]

たとえば受注データなら、担当者は `Sales_List` を一覧、`Sales_Detail` を詳細・保存に指定する。`CustomerCode` と `Amount` を通常項目、`LinesPortal` を明細、支払区分の値一覧を選択肢に割り当てる。「確定」ボタンだけを既存のFileMakerスクリプトへ接続できる。月別売上の集計は、用途が違うので別の読み取り専用OData Moduleにする。

| CLBで使いたい機能 | 推奨方式 | 設計理由 |
|---|---|---|
| 既存の受付・顧客・受注等の入力画面 | Data APIのレイアウトを通常Moduleへ対応付ける | 既存の項目、値一覧、ポータル、アクセス権を利用できる。画面の配置自体はCLBで設計 |
| 一覧・詳細で返したい項目や子の件数が違う | 同じ基底テーブルの一覧／詳細レイアウトを指定 | 一覧で明細・メモ・添付参照を毎回取得する負担を減らす |
| 表・列単位のクエリ、読み取り用の集計 | OData専用Module | 明示した列の投影、関連、集計を利用できる。集計行は編集しない |
| 伝票確定・在庫引当・親子一括更新 | 名前と入出力を登録したFileMakerスクリプト | ロック、検証、採番、必要なトランザクションをFileMaker内で完結させられる |
| 変更通知 | 機能のある版でOData Webhook | 定期的な全件読取を減らせる。イベントの欠落に備え再照合を用意 |
| DBの開閉・配布・権限管理 | 管理者の運用機能 | 業務Moduleを有効にするための資格を限定できる |

## 2. CLBのどこにつなぐか

公開されているNetSuite版では、ホストが通常の `DbAccessor` を `NetSuiteDbAccessor : IDbAccessor` で包み、これを `CustomizedModuleDataIO` に渡している。Designerも `IDbAccessorFactory` で同じように包む。FileMaker版もこの拡張点を採用する。通常の一覧・保存は既存のModule経路を通る。FileMaker固有の機能には専用の入口を設ける。[ホストの結線][NHost]・[Serverの実装][NAccessor]・[Designerの実装][NDesigner]

| 場所 | FileMaker版での仕様案 | 参照実装との対応 |
|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.FileMaker.Server` | `FileMakerDbAccessor`、接続定義、スキーマ読込、クエリ変換、HTTPクライアント、セッション取得のインターフェースを持つ | 登録済みのFileMakerデータソース名だけを処理し、他は内側へそのまま委譲。外部向けの物理接続・任意SQL・ストアドは明示エラー |
| `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` | Serverの定義モデルを参照。Toolsでメタ情報を更新し、`IDbAccessorFactory` で仮想表を既存のDbAccess UIに渡す | 起動の前段で `SpecDocCatalog` に設計仕様を登録、後段でメニューを登録。GUIとヘッドレスの設計読込は同じファイルを使う |
| Starter／Exampleのデータ経路 | 物理DB用の具象 `DbAccessor` と、外部接続を含む `IDbAccessor` を別々に保持。通常Module、リンク候補、外部のユーザーModuleを読む経路には後者を渡す | 一時ファイル、物理DBの管理処理等には前者を渡す。SQLite・FileMaker・NetSuiteを併用する場合は接続名の重複を起動時に検出 |
| ホストのログイン | Cookie発行・破棄、本人のセッション参照、ユーザー行の解決を担当。Serverには要求ごとに認証主体を渡す | NetSuiteのM2M用クライアントをそのまま流用するとFileMakerの利用者別権限を失う。セッションがないジョブには明示した実行資格が必要 |
| FileMaker固有の操作 | コンテナの転送、登録済み業務スクリプト、ポータルの編集差分、必要に応じOData集計を専用サービスへ渡す | 共通の接続解決・認可・セッション管理を通し、サーバーの登録定義から対象を決定 |

### 通常のModuleから見た契約

| CLBの入口 | コネクターが受け取るもの | FileMakerへ渡すもの／返すもの |
|---|---|---|
| `GetDataSource`・`GetCustomTableDefinitionsAsync` | データソース名と任意の仮想表名 | CLBがSQL方言を選ぶための情報、`DbTableDefinition`。NetSuite版と同じOracle方言で開始し、対象CLB版が実際に生成するSQLを採取して固定する。外部接続文字列は返さない |
| `QueryAsync` | CLBが生成したSQL文字列とバインド値 | 許可する構文と表・列を解釈し、FileMakerの取得計画に変換。返却辞書のキーはCLBが要求した列別名を保持 |
| `InsertAsync`／`ExecuteAsync` | INSERT・UPDATE・DELETEの生成SQLと値、キー、追加条件 | 定義に登録したレイアウトだけに送信。採番ID・必要な戻り引数、影響行数をCLBへ返す。追加WHEREを表現できない更新は送信前に止める |
| 通常の一覧・一括保存・ジョブ | 既存の `GetListAsync`／`SubmitWithTransactionAsync` 等が上の入口を呼ぶ | 認可・確定単位は全経路で同じ。内側のDBに対する `RollbackAsync` は、先に成功したREST要求を取り消せない |

**受注Moduleの設定例**　データソースを `FM_Sales`（`Provider=FileMaker`）、Moduleの `DbTable` を `sales_order`、金額Fieldの `DbColumn` を `amount` とする。取込定義で `sales_order → Sales_List / Sales_Detail`、`amount → 受注額` を対応付ける。CLBに見せるID列 `fm_record_id` と変更番号 `fm_mod_id` は合成列とし、実在列・他の別名との衝突を取込時に検出する。ここで示す名称は提案。利用版の通常Moduleで新規採番、キー、更新条件の往復をT01・T18で確定する。

## 3. Designerの設定と取込

| 設定場所 | 主な設定 | 既定・検査 |
|---|---|---|
| 接続 | 名前、Server／Cloud、HTTPSホスト、ファイル名、接続方式、資格情報の参照先、API版 | Data APIはv2を提案。探索先は登録済みホストから選ぶ。秘密情報をModuleへコピーしない |
| 通常Module | 接続参照、一覧・詳細・書込レイアウト、認可ポリシー、許可する操作、表示上のキー | 一覧以外は必要に応じて同一レイアウトを利用。複数レイアウト指定時は同じ基底テーブルで同一行を指すことを検証 |
| Field | CLB内の名前、レイアウト別の外部名／修飾名、型、編集可否、検索方法、値一覧、繰り返し番号 | FileMakerの名称とCLBの論理名を分離。書き込み対象はサーバーの登録フィールドだけ |
| 子／リンク | ポータルのオブジェクト名、TO、表示する項目、編集方式、子用レイアウト、親外部キー | 読み取り専用を初期値にする。子の編集・削除は関係と権限が検証できたものだけ |
| スクリプト | CLBの操作名、FileMakerのスクリプト名、レイアウト、引数・結果形式、許可ロール、副作用 | Designerの一覧から選ぶ。読み取り操作中に業務スクリプトを暗黙実行しない |
| OData Module | DB、EntitySet／TO、キー、射影、検索条件、集約、能力 | 単独で有効化。Data API Moduleの取得と保存を自動で別APIに振り分けない |

### 設計時に保存するファイル

`filemaker.<データソース名>.metadata.json` に、スキーマ版、対象ファイル・レイアウト、基底TO（テーブルオカレンス）、列別名、元の項目名・修飾名、型、操作可否、ポータルと子レイアウトの対応を持つ。接続設定には許可レイアウトを明記する。日本語名、空白、`TO::項目`、異なるレイアウトの同名項目を区別し、採番した別名は再取込で保持する。認証秘密、取得レコード、利用者固有・条件付き値一覧の実値は保存しない。

更新はToolsから明示的に実行し、更新候補を検証して同一ディレクトリ内でファイルを置換する。同じ接続への同時更新を直列化し、取得・検証・書込の失敗時は直前の定義を使う。新規プロジェクトで定義が無ければ取込手順を表示する。通常のGUI・CLI・AI設計時の読込はオフラインでも成立する。[NetSuiteのオフライン定義][NMetadata]

**取込手順**

1. 接続テストで実行予定の方式・権限を確認。DB名を入力済みなら一覧列挙権限がなくても、対象ファイルへ直接ログインできるかを試す。
2. `GET …/layouts` のフォルダを展開し、レイアウト名で `GET …/layouts/{layout}` 。`fieldMetaData`・`portalMetaData`・`valueLists` を読む。必要に応じ既知のレコードを一件だけ読み、条件付き値一覧を `?recordId=…` で検証する。[S03][S03] [S01][S01]
3. 金額・日付・選択肢等の型を提案する。入力ウィジェットの外観から型や更新権限を断定しない。静的な値一覧だけを設計時の定義に取り込む。関連値一覧は、閲覧者とレコードのコンテキストで実行時取得する。
4. 再取込は追加・欠落・型変更・ポータル所属変更・値一覧変更を差分表示。Data APIの列名変更は削除＋追加として候補を出す。手動対応付けが必要な変更は開発者が確定する。ODataで取得した不変IDがある場合も、Data API側のレイアウト項目との一致を検証して利用する。[S04][S04]
5. 取り込んだ構造と確認日時を保存。サーバーの稼働中にレイアウトが変わっても、自動的に編集可能列を増やさない。キャッシュキーは接続・ファイル・レイアウト・資格主体／権限範囲で分ける。

### 型・識別子

| FileMaker値 | CLBでの扱い | 読み書きのルール |
|---|---|---|
| `recordId` ／ `modId` | クライアント往復では不透明な文字列 | ファイル・対象表との組で識別。読込時のmodIdを保存要求に保持。業務PKと内部IDを別にする |
| UUID、品番・郵便番号等 | 文字列 | 先頭ゼロや長桁を保持。再取込・移行をまたぐ連携には業務UUID等を使う。別ファイルの同じ内部IDを同一行とみなさない |
| 数値・金額 | 項目ごとに整数／小数／文字列を決定 | binary64の丸めを試験。失われた桁を.NET decimalへの変換で復元できるとはみなさない。必要ならFileMaker側に文字列表現を定義。ODataはIEEE754Compatibleも選べる。[S05][S05] [S06][S06] |
| 日付・時刻・タイムスタンプ | 日、時刻・経過時間、日時を別々に扱う | Data APIは `dateformats: 2` を基本に入力・出力を検証。タイムゾーン情報のない日時を無条件にUTC変換しない。24時間を超える時間値も検証 |
| テキスト・値一覧 | テキスト、単一／複数選択 | 保存値と表示値を分離。チェックボックスの複数値・改行・順序は往復確認後に書込可 |
| 計算・集計・自動入力・グローバル | 計算・集計は表示、採番は既定でFileMakerに任せる | 自動入力項目の上書きは項目ごとに決定。グローバルはセッション状態として別管理 |
| 繰り返し | 要素番号と最大繰り返し数を明示 | フィールド名と番号の両方をマッピング。対応しない形を先頭要素だけで黙って保存しない |
| コンテナ | CLBの添付参照 | 閲覧時にServer経由でストリーミング。アップロードは対象ID・フィールド・繰り返し番号・必要ならmodIdを解決 |
| 未指定・空文字・null・0 | 変更の有無と値を別々に保持 | 未変更列は送信しない。空欄へのクリアは型別にFileMakerの表現を実測。0やfalseに置換しない |

CLB側でIDが数値型に限られる場合は、その版の型・最大値・仮ID変換を先に確認する。文字列からハッシュや桁切りで代理IDを作る方式は衝突する。必要なら一意制約を持つ対応表で外部キーを往復させ、削除・再登録・データ移行時の対応も決める。

## 4. GetList・詳細・リンク候補

この経路で受け取れるのは生成済みSQLとバインド値である。`FileMakerDbAccessor` が対象CLB版の単一仮想表の射影・ID・条件式・ソート・ページ・件数を検査し、型と対象列を確定したうえでData APIの要求に変換する。無条件一覧は `GET …/records`、条件ありは `POST …/_find`。SQLをFileMakerへ送信する経路は設けない。列別名やパラメーターの解決に失敗したら、条件を落として検索を続けず、非対応の式をホストへ返す。汎用JOIN・副問い合わせ・任意集計は最初の対応外。LinkFieldでJOINが生成される場合は、単独の権限付き参照または対応を証明した構文に限って有効化する。OData集計は別Moduleで指定する。[S07][S07] [S08][S08]

| CLBの条件・操作 | Data APIへの対応 | 注意点 |
|---|---|---|
| 文字列の全体一致 | `==値`。値の特殊記号をルールに沿ってリテラル化 | `=` は単語一致。氏名、全角／半角、メールアドレス、記号を実データで検証。[S09][S09] |
| 数値・日付比較／範囲 | `>`、`>=`、`<`、`<=`、`下限...上限` を型に従って生成 | 日付リテラルの解釈がAPI応答の書式と一致するか実測。異なる型や未対応式はエラー |
| AND／OR／除外 | 同じ検索要求の項目はAND、`query` 内の複数の包含要求はOR、除外要求は `omit: "true"` | 例「(大阪 OR 京都) AND 有効」は各包含要求に有効条件も複写。任意のNOT・同一列の複数条件を単なる追加キーで表さない。変換不能な式は明示 |
| 部分一致・前方一致、空欄 | FileMakerの検索記法で同等性が確認できた項目で有効化 | SQL LIKEへの機械置換は不可。ワイルドカードを含んだ利用者入力はリテラル化。索引の言語と複数行テキストに注意 |
| ページング・ソート | CLBの0基準の位置から1を加える。GETは `_offset/_limit/_sort`、find本文は `offset/limit/sort` | 一意の業務キーなどソート可能なタイブレーカーを追加。件数と次ページのために全件取得しない |
| リンク先の表示名 | 参照先Moduleの許可済みキー・表示列で検索 | 内部recordId、業務キー、値一覧の保存値を区別。閲覧者が参照できる行を返す |

**検索例（架空のレイアウト・項目名、未実測）**　大阪または京都の有効な顧客を20件返す。APIに渡すフィールド名はDesignerで対応づけたものを使用する。

```http
POST /fmi/data/v2/databases/Sales/layouts/CLB_Customers_List/_find
Content-Type: application/json
Authorization: Bearer {session-token}

{
  "query": [
    { "Prefecture": "==大阪", "Status": "==有効" },
    { "Prefecture": "==京都", "Status": "==有効" }
  ],
  "sort": [{ "fieldName": "CustomerCode", "sortOrder": "ascend" }],
  "offset": "1",
  "limit": "20",
  "dateformats": 2
}
```

詳細は `GET …/records/{id}`。総件数が戻る構成では `dataInfo.foundCount` を検索後総数、`returnedCount` を当該ページ件数として区別する。総レコード数・取得件数・条件一致件数の取り違えは最終ページで発見しやすい。取得できない場合は「総数不明」を表せるUIか、同じ権限・条件での追加照会を検証する。空検索の正規化は検索操作に限定する。

ポータル表示は親に返った `portalData` のオブジェクト名と子の内部IDで識別する。取得件数とポータルフィルター、スクロール設定を引き継ぐ。全明細の遅延取得や明細単体の編集が必要なら、子用の明示レイアウトと親外部キーで読む。親の表示行数とDB上の子総数が一致する仕様は置かない。[S10][S10] [S07][S07]

## 5. Submit・削除・添付

| 保存単位 | 推奨する呼び出し | 成功後にCLBへ返すもの |
|---|---|---|
| 新規の親1件 | POST `…/records`。入力された編集可能列だけを `fieldData` に入れる | 仮ID→実recordId、modId。自動採番・計算列は再読込 |
| 更新1件 | PATCH `…/records/{id}`。開いたときの `modId` と変更列を送る | 新しいmodId、更新結果。競合なら再読込・入力差分の確認 |
| 子を含めた保存 | 同じ親レイアウトの書込み可能なポータルは `portalData` 。別の子レイアウトなら子単位の要求として明示 | 子の実ID・変更IDがレスポンスに不足する場合は再読込。明細UUIDで新規行と照合し、行順で対応づけない |
| 子削除 | 親編集の `deleteRelated` か、独立した子の保存経路を採用 | 明示された行のみ。親の変更IDが子同士の競合を捕捉するかは要試験 |
| 親削除 | 標準DELETEは対象IDのみ。競合を避けたいModuleは、業務スクリプトでロック・変更ID確認・削除を実行 | 成功・消失・競合・不明を区別。親の削除に連動する関連削除を試験 |
| 添付追加・差替 | 親の実ID確定後に `POST …/containers/{field}/{n}?modId=…`。基点TOのコンテナにmultipartで送信 | 後続編集前に最新版を再取得。ファイルと通常レコードの保存結果は別々に記録 |
| 同一DBにおける複数操作 | 原子性が必要ならFileMakerの業務スクリプト、または独立に検証したOData change set | サブ結果やトランザクション結果を解釈。ODataは新規行へのContent-ID参照に制限あり |
| 通常DB、FileMaker、他コネクターの混在 | 原子性を必要とする要求は書込開始前に判定。個別確定を認める業務ならその契約で実行 | 各操作の成功・失敗・未実行・結果不明。異種データソース横断のロールバックを前提にしない |

**開いた時点の版を保存まで届ける。** 詳細を読んだ時点で `recordId` と `modId` を保持する。まずCLBの既存の楽観ロック列で元の値が保存時の条件に届くかを確認する。届かなければ、ホストにサーバー側の編集コンテキスト（利用者・編集中の画面・接続・仮想表・ID・元のmodId）を補い、通常Submitにも対応付ける。利用者・レコードだけをキーにすると同一利用者の別タブで版を上書きする。元の版が取れなかった編集は再読込を求める。保存直前の読取で取得した新しい版を代用しない。CLB側の追加条件がある場合、同じ行の条件と元の版の一致を確かめてから同じ版を指定してPATCHする。他テーブルの状態に依存し、競合を排除できない業務条件はロックと再確認を一緒に行う専用スクリプトに限定する。

**親子と一括保存。** ポータルでは利用者が行った追加・変更・明示削除を区別する。表示時の子IDと版を保持し、未取得行や他人が追加した行を削除候補にしない。子単位の競合検出が必須なら、子レイアウトで元の子のmodIdを使うか、明細をロックしてチェックする専用スクリプトを使う。複数HTTP要求を実行するときは成功した行の実ID、失敗行、未実行行、結果不明行を区別する。利用版の `ModuleSubmitResult` が表せない場合はホストの結果変換を実装するか、その画面の複数件保存を制限する。

根拠　[S11][S11] [S12][S12] [S13][S13] [S14][S14] [S15][S15] [S16][S16]

**更新例（未実測）**　FileMakerが返した内部ID `142`、表示時のmodId `8` を保持している場合。

```http
PATCH /fmi/data/v2/databases/Sales/layouts/CLB_Customers_Edit/records/142
Content-Type: application/json
Authorization: Bearer {session-token}

{
  "fieldData": { "ContactName": "山田 花子" },
  "modId": "8"
}
```

- `modId` は外部業務キーではない。同じ画面を二人で開いたときは、後から保存した人に「ほかの利用者が更新しました」と入力差分を返す。新しいmodIdを取得して無条件で同じPATCHを再送すると、競合を上書きする。
- 標準DELETE直前のGETは、確認と削除の間に他の更新が入る。競合付き削除が業務要件なら、同一FileMaker処理でロック取得後にID・版・権限を検証し、削除まで完了する契約を用意する。その契約がないModuleでは、削除を既定で無効にする案。競合検査不要と定めたModuleのみ標準DELETEを選択できる。
- 親と明細はCLB上で別Moduleとして表示できる。保存単位はFileMakerの関係・ポータル設定で決める。親PATCHの子エラーで親変更が残るか、別の子が残るか、対象版で確認する。複数子の原子性が必要なら、FileMakerの `Open Transaction`／`Commit Transaction`／`Revert Transaction` を使う専用スクリプトの受入試験を行う。スクリプト内の `Execute FileMaker Data API` は独立セッションのため、その呼び出しを外側トランザクションの一部として設計しない。[S16][S16] [S17][S17]
- POST作成・複製・業務スクリプト・添付でタイムアウトしたときは「結果不明」。アプリで一意な要求UUIDを保存できる場合、同じ利用者・要求と突き合わせて確定する。できない場合は人が再照合するまで二重実行を避ける。保存成功後の再読込失敗は「保存済み・表示更新失敗」として扱う。
- 親成功後の添付失敗は「親は保存済み・添付のみ失敗」。再操作は添付だけを対象とする。レコードの全体再作成・暗黙の親削除は行わない。`content-type`、容量上限、返されたURL／リダイレクト先、許可されたホストと認証の扱いを確認する。

## 6. 業務スクリプト・OData・通知の位置づけ

**業務スクリプト**　FileMakerで長年使っている「受注確定」がスクリプトなら、その中の処理をCLBに再実装する必要はない。CLBのボタン名、実行ロール、引数のスキーマ、FileMaker側のスクリプト、返り値を登録する。Data APIの `script.param` にID、modId、要求UUIDを含むJSONを単一の文字列として渡し、FileMaker側が検証。戻り値は業務ステータス・確定ID・メッセージなどを定義する。`messages[].code=0` だけで成功とせず、`scriptError`、`scriptResult` 内の業務結果も読む。機密値をData APIのGETパラメーターに載せない。必要に応じ、呼び出し契約を見直すか、ODataのPOSTスクリプトと権限を明示的に設定する。[S18][S18] [S19][S19] [S20][S20]

**OData**　当初は集計・列投影・関連参照といった読み取り用途を優先する。月別集計ではFileMaker側に年月を表す列を用意したうえで、例えば `GET /fmi/odata/v4/Sales/Orders?$apply=groupby((YearMonth),aggregate(Amount with sum as SalesTotal))` とする。通常の更新画面へ遷移するには、クリックした集計軸から通常Moduleに検索条件を渡す。合計行にData APIのrecordIdを作らない。バッチによる書込は別能力として公開し、全体成功と各サブ応答、change set境界、採番値の伝播を検証して有効化する。[S21][S21] [S15][S15]

**Webhook**　FileMaker側の更新をCLBへ知らせる場合の拡張候補。登録は運用中の権限主体を決めて行い、宛先・対象表・取得列・フィルター・失敗時の回数を設定する。`endpointHeaders` で照合用の秘密を設定し、受信側では認証後に受領を記録する。`queryHeaders` は通知の内容生成に使われる別設定。永続キュー、重複受信、順序逆転、再照合を想定する。受信内容をそのまま画面に転送せず、表示は閲覧者の権限で再取得。全削除通知の `ROWID=-1` はテーブルの再照合へ送る。通知単独を監査履歴・完全な差分同期の正本にしない。[S22][S22] [S23][S23] [S24][S24] [S25][S25]

## 7. 認証、認可、運用

| 選択 | 誰の権限でFileMakerが評価するか | CLB側で必要な処理 |
|---|---|---|
| 利用者別のファイルアカウント／Server OAuth | 実際にFileMakerへログインした利用者 | 他者とセッションを共有せず、同じ主体で一覧、詳細、値一覧、添付、スクリプトを実行。CLBサインインとFileMakerログインの対応を確認 |
| Cloudの利用者別Claris ID | 当人のClaris IDに結び付いたファイル権限 | Claris IDの発行・更新とData APIセッションの再取得を別に実装。Cloud APIの外部認証手順はClaris IDアカウントを指定。CLBのEntraトークンをそのまま転送しない。[S26][S26] |
| 専用サービスアカウント | FileMakerが認識するのはサービスアカウント | CLB Serverで利用者・行・列・操作を認可。FileMaker上の更新者とCLBの業務操作者を別に監査。FileMaker既存の利用者別行権限を残したい案件では利用者別接続を選択 |
| 管理・Designerの探索 | 管理者／設計者のトークン | アプリの実行トークンから分離。設計者が見つけた項目を実行者が読めるかは実行時に確認 |

### FileMakerのアカウントでCLBにサインインする

最初に出す構成は **FileMaker Serverのファイルアカウントで本人を認証し、そのセッションを使って同じファイルの業務データを操作する方式**。CLB本体の認証方針を保ち、ログイン画面とCookie発行はStarter側、FileMakerとの通信はコネクター側に置く。[Serverのログイン][FAuth]・[Cloudのログイン][FCloud]・[セッションの有効期間][FSession]

1. ホストのログイン画面でFileMaker接続先を設定から選ぶ。Server側からTLSで対象ファイルの `POST …/sessions` に資格を送り、成功した本人のData APIセッションを受け取る。対象ファイルでData APIを許可し、権限セットに `fmrest` と必要なレイアウト・行・項目権限を付与する。失敗ならCLBのCookieを発行しない。
2. アプリのユーザーは、①ローカルの `AppUser` に接続先・ファイルと検証済みアカウント識別子を対応付ける、または②同じ本人セッションで指定したFileMakerのユーザー用レイアウトを読み、一意な業務UUIDを取得する。通常セッションの応答はトークンなので、正式アカウント名が必要なら、認証済みセッションで現在のアカウント名を返す専用スクリプト等を用意する。[Get ( AccountName ) の仕様][FAccount]。UUIDやCLBロールはサーバーで確定する。ユーザー行なし・重複・無効ならセッションを閉じてログイン失敗とする。CLB独自のユーザー行が不要なホストでは認証済み主体をアプリ内の不変IDに明示的に結び付ける。
3. ホストはCLB用認証Cookieを発行する。Cookieにはサーバー側セッションの参照を保持し、FileMakerパスワード・Data APIトークンをブラウザーや設計ファイルに保存しない。セッションは接続・ファイル・利用者・CLBログイン単位で保持。リクエストスコープのアクセサーが同じログインの参照を解決する。複数インスタンスでは共有セッションストアまたは明示したアフィニティを使う。
4. Data APIセッションは、そのトークンの最後の呼び出しから15分で失効する。CLBのCookieが有効でも、FileMakerの失効が判明したら再認証を要求する。Serverのファイルアカウントのパスワードは再接続用に保存しない。期限切れ時の未送信入力は保持できる設計とし、結果不明の書込を自動再開しない。ログアウト時はCLBセッションを直ちに破棄し、FileMakerにも `DELETE …/sessions/{token}` を試みる。
5. Serverに設定したOAuth IdPを使うときはFileMakerが要求するリクエストIDとidentifierを受け渡す。[ServerのOAuth手順][FOAuth]。CloudはClaris IDのトークン（`FMID`）で当該ファイルのData APIセッションを作る。対象のチームとファイル権限を確認する。同じIdPをCLBのOIDCにも用いても、CLBのIDトークンだけでこれらのセッションは成立しない。

NetSuite版の `OidcLogins` はアプリへのログイン用で、業務APIは別のM2M Entity・ロールを使う。FileMakerの共有サービスアカウント方式を選んだ場合だけ、これと同じ責任分担になる。FileMaker本人方式では、外部ユーザー表の解決にも取得済みの本人セッションを使う。HTTP要求のないジョブでCLBのuserIdだけからFileMakerセッションを推定しない。ジョブ接続を別途構成するか、本人の有効な委任が必要な操作として中止する。[NetSuiteの実行主体][NRole]・[ホストのユーザー解決][NLogin]

セッションプールのキーは最低でも接続先、ファイル、資格主体、CLBテナント・権限境界で分ける。グローバル値を変更する一連の処理は専用セッションに固定するか、排他的に借りて破棄する。並列利用と利用者切替で前の値が残らないことを試験する。読み取りの再認証は回数を制限し、スクリプト付きGET・作成・更新の不明応答は自動再送の対象から外す。[S27][S27] [S28][S28] [S29][S29]

FileMaker呼び出し前にCLBのModule・項目・行スコープを適用する。サービスアカウント方式の一覧・件数・関連値一覧にサーバー側制約を正確に加えられない場合は、その組み合わせを提供しない。直接渡されたIDでの詳細取得・更新・添付にも同じ所属検証が必要。登録レイアウトのフィールドを減らすことは転送量削減に役立つが、資格主体の権限設定も別途行う。[S30][S30]

ログには相関ID、CLB業務操作者、接続名、Module、操作、必要な外部識別子、HTTP／FileMaker／スクリプトコード、所要時間、転送量、確定状態を残す。パス内トークン、Authorization、refresh token、コンテナ参照の署名値、入力内容はマスク。FileMaker側の業務更新者・更新日時・履歴の有無は対象ファイル設計ごとに確認する。

## 8. 段階と実機での合格基準

**最初の縦切り**　FileMaker Serverの検証ファイルを一つ、標準的なFileMakerアカウントを一つ用意し、Designerで選んだレイアウトを通常のCLB一覧で表示。そのまま詳細を開き、1件作成、2画面で同時編集、片方の保存を競合として返すところまでを一つの成果とする。Cloudや本番の資格方式は独立した試験を行う。接続資格や検証用DBは今回提供されておらず、次表は未実施。

| ID | 試験と入力 | 合格条件 |
|---|---|---|
| T01 | 実際のCLB版・対象ホストで、通常ModuleとFileMaker Moduleを同居 | 通常の一覧・詳細・リンク選択・Submitで正しい処理へ分岐。対応外操作からSQL実装へ入らない |
| T02 | ServerのBasic／OAuth、CloudのClaris IDを方式ごとに試す。時間切れ・ログアウト・同時要求も試す | 権限主体が変わらず復旧。書込結果が不明なら再送しない。秘密が記録されない |
| T03 | 2レイアウト、値一覧、ポータル、計算・繰り返し項目を含む既存ファイルを取込。後から名称変更 | 項目間の対応と差分を表示。条件付き値一覧を別レコード・別利用者で共有しない |
| T04 | 0件、1件、100件超。都道府県OR＋状態AND、特殊記号、仮名、範囲検索、複合ソート | UIとFileMakerで比較して同じ対象を表示。最後のページの件数と検索後総数が正しい。対応外条件は実行前に判定 |
| T05 | 新規採番、未変更・空・0、金額境界、長い外部キー、日本語日付、時刻、UUID | 既定値を壊さず往復。桁落ちや時刻ずれを検出できる。仮IDが実IDに置換される |
| T06 | 利用者A・Bが同じ行を開きA→Bの順に更新。次にロック中、削除済みでも実施 | Bは競合／使用中／消失を区別し、Aの更新を保持。削除ポリシーを試験して記録 |
| T07 | 51明細以上の親、フィルター、縦スクロール無効、有効、同じTOの別ポータル | 行を取りこぼした状態で全置換しない。再表示で欠落行の削除が発生しない |
| T08 | ポータル新規・編集・明示削除、別利用者が子のみ更新、別の親の子ID、途中で不正明細 | 親子所属と権限を検証。親・各子の確定状態と実IDを照合。保証できた単位だけを書込可能にする |
| T09 | 作成応答消失、親成功後の添付失敗、再読込失敗、同じ要求UUIDで再試行 | 二重作成を防止。不明と一部成功を区別。操作ごとの継続・照合ができる |
| T10 | 通常・外部保存コンテナ、繰り返し番号、関連先添付、権限剝奪後のダウンロード | 対象利用者だけに配信。差し替え時のmodId不一致を検出。関連先は正しい子レイアウトへ送信 |
| T11 | CLB利用者2人、FileMaker権限2種。ID直指定・リンク候補・値一覧・件数・添付・スクリプト | 許可のない行や項目を他経路から取得・変更できない。意図した操作者がログに残る |
| T12 | 直接更新と業務スクリプトの比較。親更新後にスクリプトがエラー、または業務エラーを正常応答で返す | トリガ依存を識別し既存の業務制約を満たす。後段エラーで既に保存された行を再作成しない |
| T13 | ODataのEntitySetのキーがUUIDの例とROWIDの例。集計、フィルター、10,000行超、数値精度 | 対象キーを誤用しない。nextLinkで続行。非対応のany/all等に依存せず、集計結果を書き戻さない |
| T14 | ODataバッチ・change set中の2件目を故意に入力検証エラーにする。通常DB混在要求も試す | 原子性の単位を確認。親採番後の参照方式が使えない構成は事前に判定。各サブ応答を確認 |
| T15 | 対応版でWebhook登録・確認・テスト・更新・全削除・解除。受信側を一時停止 | 認証、再送、重複、再開時の再照合を確認。版とイベント別の実測を記録 |
| T16 | 想定件数の一覧・添付・同時接続、Cloudで転送量を前後比較 | 画面あたりの呼出回数、p95、転送量、同時セッション数を採取。顧客の応答要件・契約内に収まる |
| T17 | Exampleの通常ログインから、ローカルユーザー表とFileMakerユーザー用レイアウトを切替。2人の権限セットを分け、Cookie有効中にFileMaker失効・再ログイン・ログアウト | 両方式で通常画面まで到達。本人のデータ範囲を維持し、別人・ジョブ・別ファイルへセッションを流用しない |
| T18 | 導入版CLBの通常Moduleから、単一表照会・追加WHERE・楽観ロック・リンク検索・一括登録の生成SQLと引数を採取。同じ利用者が2タブで開いて順に保存 | 式と条件を省略せず、非対応なら通信前に停止。古いタブの更新が競合し、採番ID・件数が通常UIへ戻る |
| T19 | Designerでメタ情報を取込後、ネットワークを切ってGUI・CLIで再度開く。更新失敗と同時更新を試す | 最後に成功した定義が両者で一致。手修正を保ち、トークン・実データを含まない |
| T20 | Aがポータルを開きBが行を追加、Aは既存行の数量だけを変更。2件の一括登録の2件目で失敗 | Bの行を保持。既に確定したIDと再照合が必要な行が本番設定の画面でも判別できる |

試験の証跡にはServer／Cloud、ビルド、FileMakerファイルの版、CLB／Starter／コネクターの版、資格種別、匿名化した要求・応答、保存前後の値を残す。先にHTTPモックで生成SQL・応答・確定状態、Example経由でログイン・リンク・Submit、Designerでオフライン取込を自動化する。その後、Serverの実ファイルを使い、T01・T02（ファイルアカウント）・T03～T06・T11・T17～T20で通常Moduleの動作を確認する。業務要件に応じて親子・添付・スクリプト、次にOData集計・バッチ・Webhookを開放する。管理APIの一括提供は通常Moduleのリリース条件に含めない。

## 9. CLB側の参照コミット

2026-11-16に公開NetSuiteリポジトリの `main` を取得し、コミット `a9d3991a0a33a2e6b5173f13a01e184054f30923` の仕様・Server・Designer・Example・試験コードを照合した。上記はこの実装に基づくFileMaker向けの設計提案。対応済み機能や実機試験の結果ではない。

- [NetSuiteのServer組込][NHost]、[アクセサー実装][NAccessor]、[Designer初期化][NDesigner]、[メタ情報の保存][NMetadata]
- [業務APIのM2M主体][NRole]、[アプリの外部ログイン][NLogin]、[各機能のレビュー](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/main/Docs/07_connector_review.md)

次のリンクは既存のプリザンター連携資料で確認された参照版。実装前には導入先が使うコミットで同じ入口を照合する。

- [Starterのクライアント側ModuleDataService][G08]
- [StarterのModuleDataController][G02] ／ [ホスト固有のCustomizedModuleDataIO][G03]
- [ExtrasのServer拡張例][G04] ／ [Designer初期化][G07]
- [通常Submitの契約と返却値][G05] ／ [DbAccessor実装][G06]

[G02]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter/blob/964caa857e76f8cad01c36817b264c186923b4e7/Source/Hosts/Cookie/LowCodeApp.Server/Controllers/ModuleDataController.cs
[G03]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter/blob/964caa857e76f8cad01c36817b264c186923b4e7/Source/Hosts/Cookie/LowCodeApp.Server/Infrastructure/CustomizedModuleDataIO.cs
[G04]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras/blob/a624a58c38f4408aa15141fd87ca0df10c22bdfe/Source/Codeer.LowCode.Blazor.Extras.Server/Auth/PasswordHashingModuleDataIO.cs
[G05]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/f33008f85a264e57faa0d34184a2a378f40eba61/JP/user_code/data_submit.md
[G06]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.DbAccess/blob/15cc730b511585cbe6dde5d3ef9d35325605821c/Source/Codeer.LowCode.Blazor.DbAccess/DbAccessor.cs
[G07]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras/blob/a624a58c38f4408aa15141fd87ca0df10c22bdfe/Source/Codeer.LowCode.Blazor.Extras.Designer/ExtrasDesignerInitializer.cs
[G08]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter/blob/964caa857e76f8cad01c36817b264c186923b4e7/Source/Hosts/Common/LowCodeApp.Client.Shared/Services/ModuleDataService.cs

## 出典

本文・表の資料番号は操作別の公式ページを指す。

- S01　[Get layout metadata](https://help.claris.com/en/data-api-guide/content/get-layout-metadata.html)
- S02　[Design the FileMaker Data API solution](https://help.claris.com/en/data-api-guide/content/design-app.html)
- S03　[Get layout names](https://help.claris.com/en/data-api-guide/content/get-layout-names.html)
- S04　[Get metadata](https://help.claris.com/en/odata-guide/content/get-metadata.html)
- S05　[URL and data format notes](https://help.claris.com/en/data-api-guide/content/url-data-format-notes.html)
- S06　[Write OData API calls](https://help.claris.com/en/odata-guide/content/write-odata-api-calls.html)
- S07　[Get a range of records](https://help.claris.com/en/data-api-guide/content/get-range-of-records.html)
- S08　[Perform a find request](https://help.claris.com/en/data-api-guide/content/perform-find-request.html)
- S09　[Finding text and characters](https://v-fmhelp.filemaker.com/en/pro-help/content/finding-text.html)
- S10　[Get a single record](https://help.claris.com/en/data-api-guide/content/get-single-record.html)
- S11　[Create a record](https://help.claris.com/en/data-api-guide/content/create-record.html)
- S12　[Edit a record](https://help.claris.com/en/data-api-guide/content/edit-record.html)
- S13　[Delete a record](https://help.claris.com/en/data-api-guide/content/delete-record.html)
- S14　[Upload container data](https://help.claris.com/en/data-api-guide/content/upload-container-data.html)
- S15　[Batch requests](https://help.claris.com/en/odata-guide/content/batch-requests.html)
- S16　[Open Transaction](https://help.claris.com/en/pro-help/content/open-transaction.html)
- S17　[Execute FileMaker Data API](https://help.claris.com/en/pro-help/content/execute-filemaker-data-api.html)
- S18　[Run a script](https://help.claris.com/en/data-api-guide/content/run-a-script.html)
- S19　[Run a script with another request](https://help.claris.com/en/data-api-guide/content/run-script-with-another-request.html)
- S20　[Run scripts](https://help.claris.com/en/odata-guide/content/run-scripts.html)
- S21　[Query option $apply](https://help.claris.com/en/odata-guide/content/query-option-apply.html)
- S22　[Webhook options](https://help.claris.com/en/odata-guide/content/webhook-options.html)
- S23　[Create a webhook](https://help.claris.com/en/odata-guide/content/webhook-option-create.html)
- S24　[Invoke a webhook](https://help.claris.com/en/odata-guide/content/webhook-option-invoke.html)
- S25　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S26　[Using Claris ID for external authentication](https://help.claris.com/en/customer-console-help/content/create-fmid-token.html)
- S27　[Connect to or disconnect from a database](https://help.claris.com/en/data-api-guide/content/connect-disconnect-database.html)
- S28　[Validate a database session](https://help.claris.com/en/data-api-guide/content/validate-database-session.html)
- S29　[Set global field values](https://help.claris.com/en/data-api-guide/content/set-global-field-values.html)
- S30　[Define privilege sets](https://help.claris.com/en/security-guide/content/define-privilege-sets.html)

[S01]: https://help.claris.com/en/data-api-guide/content/get-layout-metadata.html
[S02]: https://help.claris.com/en/data-api-guide/content/design-app.html
[S03]: https://help.claris.com/en/data-api-guide/content/get-layout-names.html
[S04]: https://help.claris.com/en/odata-guide/content/get-metadata.html
[S05]: https://help.claris.com/en/data-api-guide/content/url-data-format-notes.html
[S06]: https://help.claris.com/en/odata-guide/content/write-odata-api-calls.html
[S07]: https://help.claris.com/en/data-api-guide/content/get-range-of-records.html
[S08]: https://help.claris.com/en/data-api-guide/content/perform-find-request.html
[S09]: https://v-fmhelp.filemaker.com/en/pro-help/content/finding-text.html
[S10]: https://help.claris.com/en/data-api-guide/content/get-single-record.html
[S11]: https://help.claris.com/en/data-api-guide/content/create-record.html
[S12]: https://help.claris.com/en/data-api-guide/content/edit-record.html
[S13]: https://help.claris.com/en/data-api-guide/content/delete-record.html
[S14]: https://help.claris.com/en/data-api-guide/content/upload-container-data.html
[S15]: https://help.claris.com/en/odata-guide/content/batch-requests.html
[S16]: https://help.claris.com/en/pro-help/content/open-transaction.html
[S17]: https://help.claris.com/en/pro-help/content/execute-filemaker-data-api.html
[S18]: https://help.claris.com/en/data-api-guide/content/run-a-script.html
[S19]: https://help.claris.com/en/data-api-guide/content/run-script-with-another-request.html
[S20]: https://help.claris.com/en/odata-guide/content/run-scripts.html
[S21]: https://help.claris.com/en/odata-guide/content/query-option-apply.html
[S22]: https://help.claris.com/en/odata-guide/content/webhook-options.html
[S23]: https://help.claris.com/en/odata-guide/content/webhook-option-create.html
[S24]: https://help.claris.com/en/odata-guide/content/webhook-option-invoke.html
[S25]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S26]: https://help.claris.com/en/customer-console-help/content/create-fmid-token.html
[S27]: https://help.claris.com/en/data-api-guide/content/connect-disconnect-database.html
[S28]: https://help.claris.com/en/data-api-guide/content/validate-database-session.html
[S29]: https://help.claris.com/en/data-api-guide/content/set-global-field-values.html
[S30]: https://help.claris.com/en/security-guide/content/define-privilege-sets.html

[NHost]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Source/Example/LowCodeApp.Server/Infrastructure/DataService.cs#L24
[NAccessor]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Source/Codeer.LowCode.Blazor.Connectors.NetSuite.Server/NetSuiteDbAccessor.cs#L49
[NDesigner]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Source/Codeer.LowCode.Blazor.Connectors.NetSuite.Designer/NetSuiteDesignerInitializer.cs#L24
[NMetadata]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Docs/NetSuite.md#L121
[NRole]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Docs/NetSuite.md#L25
[NLogin]: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite/blob/a9d3991a0a33a2e6b5173f13a01e184054f30923/Docs/NetSuite.md#L213
[FAuth]: https://help.claris.com/ja/data-api-guide/content/log-in-database-session.html
[FCloud]: https://help.claris.com/ja/data-api-guide/content/log-in-database-session-claris-id.html
[FSession]: https://help.claris.com/ja/data-api-guide/content/connect-disconnect-database.html
[FOAuth]: https://help.claris.com/ja/data-api-guide/content/log-in-database-session-oauth.html
[FAccount]: https://help.claris.com/ja/pro-help/content/get-accountname.html
