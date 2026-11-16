# FileMaker 接続API調査

**Codeer.LowCode.Blazor.Connectors.FileMaker**  
調査日　2026-11-15　／　対象　Claris FileMaker Server・FileMaker CloudがホストするカスタムApp

## 1. どのAPIを、何に使うか

既存のFileMakerアプリをCLBの画面から扱うなら、まず**レイアウトをData APIで読む**。同じ顧客テーブルでも、「営業用の一覧」「編集用の詳細」「請求先を選ぶ値一覧」は別の公開単位になり得る。レイアウトメタデータから項目、ポータル、値一覧をまとめて取得できる。一方、レイアウトが持っていない列を投影したい集計には、ODataのテーブル・オカレンスと `$apply` が適する。[S01][S01] [S02][S02] [S03][S03]

| 接続面 | 公開単位 | CLBでの使い道 | 採用案 |
|---|---|---|---|
| FileMaker Data API | DBセッション、レイアウト、レコード | Designer取込、通常Moduleの一覧・詳細・保存、業務スクリプト | 標準候補 |
| FileMaker OData API | テーブル・オカレンス、項目、ナビゲーション、スクリプト | 集計・投影・テーブル単位照会、変更通知。書き込み・バッチ・スキーマ操作も調査対象 | 用途を選ぶ拡張 |
| FileMaker Admin API／Cloud専用管理API | サーバー、ファイル、利用者、スケジュール等 | 稼働・配備・権限管理 | 運用系。業務Moduleから独立 |
| ODBC／JDBC、XML／PHP | SQLまたは従来のWeb公開 | 既存システムの接続方式を判別 | 互換性調査 |
| WebDirect、URL、JavaScript、Claris Connect、Claris MCP等 | 画面、フロー、AIツール | 既存アプリを開く、外部連携やAIから利用する | 周辺の接続方式 |

**網羅性の基準**　公開Data APIガイドの接続・メタデータ・レコード・検索・グローバル・コンテナ・スクリプト各章、ODataの全操作章、Admin API比較表の24区分187操作、同梱Reference外のCloud専用操作を照合した。Adminの全行は[管理APIの対応表](03_filemaker_admin_api_matrix.md)を参照。SQL、CWP、SDK等は外部接続に関わるインターフェースと提供機能を対象とした。顧客が作ったスクリプト名、テーブル、レイアウトは接続先で列挙する。製品同梱の版別Referenceと顧客環境は未取得。以下は公開仕様で、実機試験結果は[設計案の受入試験](02_filemaker_connector_spec.md)で取得する。[S04][S04] [S05][S05] [S06][S06] [S07][S07] [S08][S08]

## 2. 導入条件と認証

| 経路 | サーバー側の条件 | 呼び出し側の処理 |
|---|---|---|
| Data API・Server | Admin Consoleでエンジンを有効化。権限セットに `fmrest`、必要なレイアウト・レコード・フィールド・スクリプト権限 | HTTPSでDBセッション開始。FileMakerファイルアカウントのBasic、またはFileMakerのOAuthフロー。以後Data APIセッショントークンをBearer送信。[S09][S09] [S10][S10] [S11][S11] [S12][S12] |
| Data API・Cloud | 対象ファイルへのClaris IDのアクセスと `fmrest` | Claris IDトークンを `Authorization: FMID …` でセッション開始に使用。その応答の `X-FM-Data-Access-Token` を後続のデータ要求に使う。[S13][S13] |
| OData・Server | ODataリスナーを有効化。権限セットに `fmodata` | ファイルアカウントのBasicを各要求に付与。ServerのOAuth用ヘッダーを使う手順もある。[S14][S14] [S15][S15] [S16][S16] [S17][S17] |
| OData・Cloud | ODataを有効化。Claris IDに対応するファイル権限 | 各要求に `Authorization: FMID …`。Data APIのBearerセッションとは別管理。[S16][S16] |
| Admin API・Server／Cloud | 管理用の資格・設定 | ServerのBasic／PKI、CloudのFMIDで管理トークンを発行。Bearerを再利用する。Cloudのファイル配布・チーム管理には別手順あり。[S18][S18] [S19][S19] [S20][S20] |
| CloudのClaris ID発行 | 公式手順はClaris IDアカウント。Cloudの画面で外部IdPを使えることをAPIログインに流用しない | 公式の構成取得エンドポイントからリージョン、UserPool ID、Client IDを取得し、Cognito認証を行う。Claris IDトークンは1時間、資料上のrefresh tokenは1年。失効・再認証も扱う。[S21][S21] |

Data APIのDBセッションはログアウトまたは最後の利用から15分で失効する。API名・ファイル名の大文字小文字をセッション中に変えない。DB名・レイアウト名・フィールド名はパスセグメント単位でエンコードする。日本語名、半角スペース、スラッシュを含む名前も試験対象。ブラウザーからの直接呼び出しではなくCLB Serverから接続する。Data APIはCORSとOPTIONSに対応していない。[S22][S22] [S23][S23] [S04][S04]

**版と利用量**　Data APIの `v1`、`v2`、`vLatest` は製品の年版とは別。v1のポータル結果はフォーム／表形式の表示設定に依存し、v2はフォーム形式基準。クライアント仕様はv2に固定する案。FileMaker Server 21.1.1以降はData API／ODataの年間利用上限が撤廃されている。FileMaker Cloudの契約にはData APIとODataの年間送信量枠がある。2026年版Serverの存在を確認したが、Cloudに同じビルド・機能が配備されているとは仮定しない。[S24][S24] [S25][S25] [S26][S26] [S27][S27]

## 3. FileMaker Data API 操作台帳

表中の `D` は `/fmi/data/{v}`、`B` は `D/databases/{database}`、`L` は `B/layouts/{layout}`。`id` はそのFileMakerレコードの内部ID。応答は通常 `response` と `messages[]` を持つ。操作ごとの認証の違いに注意する。

| # | 操作 | HTTPと接続先 | 入出力・CLBでの意味 | 根拠 |
|---|---|---|---|---|
| D01 | ホスト情報 | GET `D/productInfo` | 認証不要。エンジン名・日付／時刻書式。詳細なビルド識別は別途記録 | [S28][S28] |
| D02 | 公開DB一覧 | GET `D/databases` | 名前のリスト。ServerのDB絞り込み設定により認証の要否が変わる。既知のDBへ直接接続する設定も用意 | [S29][S29] |
| D03 | ログイン | POST `B/sessions` | Basic＋JSON `{}`。トークンを受け取る | [S11][S11] |
| D04 | 外部FileMakerファイルの認証 | POST `B/sessions` | `fmDataSource[]` にファイル別の認証情報またはOAuth値。追加ファイルへのアクセス時に初めて失敗する場合あり。任意の外部ODBC接続を設定する操作とは異なる | [S30][S30] |
| D05 | OAuthログイン | GET `/fmws/oauthproviderinfo`、GET `/oauth/getoauthurl`、IdP認証後に POST `B/sessions` | 追跡ID、FileMaker応答の要求ID、IdPからのidentifierを対応づけ、`X-FM-Data-OAuth-Request-Id` と `X-FM-Data-OAuth-Identifier` を渡す | [S12][S12] |
| D06 | Cloudログイン | POST `B/sessions` | Claris IDトークン＋ `{}`。以後はファイルのDBセッション | [S13][S13] |
| D07 | セッション確認 | GET `D/validateSession` | Bearer。`isSessionInUse` は使用中か次の処理を受けられるかを示す | [S31][S31] |
| D08 | ログアウト | DELETE `B/sessions/{token}` | トークンがパスに入る。アクセスログではパスの該当部分も伏せる | [S32][S32] |
| D09 | レイアウト一覧 | GET `B/layouts` | フォルダ階層を展開して選択候補を得る | [S33][S33] |
| D10 | レイアウト詳細・値一覧 | GET `L`、GET `L?recordId={id}` | `fieldMetaData`、`portalMetaData`、`valueLists`。関連値一覧は対象レコードを指定。保存値と表示値を区別 | [S01][S01] |
| D11 | スクリプト一覧 | GET `B/scripts` | フォルダを含む名前の一覧。引数・業務結果の型はアプリとの個別契約 | [S34][S34] |
| D12 | 作成 | POST `L/records` | `fieldData`、任意で `portalData`。作成した `recordId`・`modId` を返す。明示しない項目ではFileMakerの自動入力を活かす | [S35][S35] |
| D13 | 1件取得 | GET `L/records/{id}` | 項目・ポータル・内部ID・変更IDを取得。詳細画面用 | [S36][S36] |
| D14 | 範囲取得 | GET `L/records` | `_offset`・`_limit`・`_sort`。省略時は1件目から最大100件。複数列ソートに対応 | [S24][S24] |
| D15 | 条件検索 | POST `L/_find` | `query[]`、`omit`、`sort`、`offset`、`limit`。検索後の親集合とポータルの行範囲は個別に指定 | [S37][S37] |
| D16 | 部分更新 | PATCH `L/records/{id}` | `fieldData` の変更項目とトップレベルの `modId`。版不一致は更新されない | [S38][S38] |
| D17 | 複製 | POST `L/records/{id}` | そのレコードを複製し、新ID・変更IDを取得。再送で二重複製し得る | [S39][S39] |
| D18 | 削除 | DELETE `L/records/{id}` | 削除ページに `modId` 条件の記載なし。競合検出必須時の実装は設計案参照 | [S40][S40] |
| D19 | セッションのグローバル値 | PATCH `B/globals` | `globalFields` に `テーブル::項目` と値。検索条件としてグローバル項目を直接送ることはできない | [S41][S41] [S37][S37] |
| D20 | コンテナに格納 | POST `L/records/{id}/containers/{field}/{repetition}` | multipartの `upload` パート。繰り返し番号と任意のクエリ `modId`。指定レイアウトの基点TOのフィールドが対象。関連先は子用レイアウトで送る | [S42][S42] |
| D21 | コンテナを取得 | GET レコード値として返ったURL | サーバーが返した参照から実体を取得。パスを組み立てず、資格の提示／リダイレクトは設置設定で確認 | [S23][S23] |
| D22 | スクリプト実行 | GET `L/script/{script-name}` | `script.param` は単一の文字列。返却の `scriptError` と `scriptResult` を確認。GETでも副作用がある | [S43][S43] |
| D23 | 既存操作にスクリプトを付ける | レコード取得・検索・作成・編集・複製・削除へのオプション | 実行前 `script.prerequest`、操作後かつソート前 `script.presort`、ソート後 `script`。各 `.param`／結果／エラーを個別に扱う。GET・DELETEはURL、POST・PATCHは対応する操作の本文 | [S44][S44] |
| D24 | 親子の読取・書込・削除 | 親レコードのGET／POST／PATCHに組み込む | `portalData` で子の読取・追加・更新、親編集の `fieldData.deleteRelated` で指定子を削除。子の所属・権限・変更IDを確認 | [S36][S36] [S35][S35] [S38][S38] |

**取得件数と検索**　`GET records` のクエリは `_limit` だが `POST _find` の本文は `limit`。いずれも開始は1。`portal` を省略するとレイアウト内の全ポータルが対象。ポータルの取得既定は50行で、レイアウトのフィルターやスクロール設定にも左右される。ページに見えていない子を「削除された」と推定しない。`layout.response` に同じ基底テーブルの別レイアウトを指定して応答を軽くできる。[S36][S36] [S24][S24] [S37][S37]

**値の意味**　通常の文字入力はFileMakerの検索構文で解釈される。文字列のフィールド全体一致は `==`、単語一致は `=`。記号のリテラル化と日本語索引の挙動を区別する。`dateformats` は0＝米国、1＝ファイルロケール、2＝ISO 8601。保存値を受け取り、画面の書式はCLBで決める。Data APIの数値は一般にbinary64として扱われるため、金額や長い番号は精度の実測が要る。[S45][S45] [S37][S37] [S46][S46] [S23][S23]

**保存と業務ロジック**　作成・更新には `options.entrymode` と `options.prohibitmode` があり、`script` を指定すると入力検証／自動入力に関する動作が変わる。標準Moduleは既定の `user` を維持する。直接データ操作はFileMaker画面のスクリプトトリガを起動しない。既存の業務処理が画面イベントにある案件では、呼び出す業務スクリプトを明示する。[S35][S35] [S38][S38] [S46][S46]

**障害判定**　HTTPステータス、`messages[].code`、スクリプト別のエラーを個別に記録。FileMakerの401は該当レコードなし、HTTP 401は認証失敗。検索でHTTP 200・空集合を返す版もある。101はレコード消失、301は他利用者の使用中、306は変更ID不一致、512は他利用者による変更、952はData APIトークン不正、953は送信枠超過、956はセッション数上限。更新結果が不明のときと、拒否が確定したときを区別する。[S47][S47] [S48][S48] [S49][S49] [S44][S44]

## 4. OData API 操作台帳

`O` は `/fmi/odata/v4`、`B` は `O/{database}`、`T` は公開テーブル・オカレンス、`K` はODataメタデータで特定した型付きキー。文字列キーなら `T('C-100')` のように表す。通常操作はテーブル／オカレンス単位。Data APIのレイアウト名や `recordId` をそのまま `T`・`K` に代入しない。[S02][S02] [S50][S50] [S51][S51]

| # | 操作 | HTTP・資源・オプション | 用途または制約 | 根拠 |
|---|---|---|---|---|
| O01 | 認証 | 各要求にBasic（Server）／FMID（Cloud）。ServerのOAuthは公式の `POST B/$metadata` 例と要求ID・identifier | OAuthプロバイダーの列挙・追跡はData APIと共通の補助URL。OAuth利用時の要求方式は対象版で確認 | [S16][S16] [S17][S17] |
| O02 | DB一覧、テーブル・オカレンス一覧 | GET `O`、GET `B` | 接続先とEntitySetを検出 | [S52][S52] [S02][S02] |
| O03 | メタデータ、システム表 | GET `B/$metadata`、GET `B/{system-table}` | 型、キー、関連、値一覧、注釈。大規模スキーマの部分取得は対応版で検証 | [S50][S50] [S02][S02] [S53][S53] |
| O04 | テーブル行、件数 | GET `B/T`、GET `B/T/$count` | 一度に最大10,000件。超過時は返却されたnextLinkで続行 | [S54][S54] [S55][S55] |
| O05 | 行、フィールド、実体 | GET `B/T(K)`、`B/T(K)/F`、`B/T(K)/F/$value` | 繰り返し項目は番号指定可。生値取得での既定は先頭。コンテナは必要時のみ取得 | [S51][S51] [S56][S56] [S57][S57] |
| O06 | 関連表・クロス結合 | GET `B/T(K)/Related`、GET `B/$crossjoin(T1,T2)` | ナビゲーションによる関連参照と、無関係な集合を結ぶ照会。列・絞り込み・件数を指定 | [S58][S58] [S59][S59] |
| O07 | 追加 | POST `B/T` | 項目値を送信。JSON／Atom。繰り返し番号の指定可 | [S60][S60] |
| O08 | 更新・削除 | PATCH／DELETE `B/T(K)` | 更新は個別ページのPATCHを採用。OData共通ガイドのPUTの記述と個別ページは下記参照 | [S61][S61] [S62][S62] [S63][S63] |
| O09 | 関連の追加・差替・解除 | POST／PATCH／PUT `B/T(K)/Related/$ref`、DELETE `B/T(K)/Related(K2)/$ref` | リンクの操作。子レコード自体の削除とは異なる。関連定義に依存 | [S64][S64] |
| O10 | 件数・絞り込み | `$count=true`、`$filter` | 件数はフィルター適用後、top／skip適用前。検索フォームや絞り込みに利用 | [S65][S65] [S66][S66] |
| O11 | 列・関連の投影 | `$select`、`$expand` | `ROWID`・`ROWMODID` は明示投影可。コンテナ・集計フィールドの既定除外に注意 | [S67][S67] [S68][S68] |
| O12 | ソート・ページング | `$orderby`、`$top`、`$skip` | skipは0基準。複数項目で安定ソート。orderby内の組み込み関数は非対応 | [S69][S69] [S70][S70] |
| O13 | 集約 | `$apply=groupby(…)`、`aggregate(…)` | sum、min、max、average、countdistinct等。集計結果の行は読み取り専用Moduleにできる | [S03][S03] |
| O14 | バッチ・変更セット | POST `B/$batch` | multipart/mixed。通常のサブ要求と原子性を持つchange setを区別。新規作成行を `$<Content-ID>` で参照する方式は非対応 | [S71][S71] |
| O15 | スクリプト | POST `B/Script.{name}` または `B/Script.FMSID:{id}` | 引数なしは空本文、ありは `scriptParameterValue`。結果は `scriptResult.code` と `resultParameter`。無人実行可能なスクリプト向け | [S72][S72] |
| O16 | コンテナ付き行を追加 | POST `B/T` | Base64値と任意のファイル名注釈を送る | [S73][S73] |
| O17 | コンテナを更新・取得 | PATCH `B/T(K)/F`（バイナリ）、PATCH `B/T(K)`（Base64）、GET `B/T(K)/F/$value` | バイナリ更新はContent-TypeとContent-Dispositionで型と名前を指定。Base64更新はデータから型を推定 | [S74][S74] [S75][S75] [S57][S57] |
| O18 | テーブル作成・削除 | POST `B/FileMaker_Tables`、DELETE `B/FileMaker_Tables/T` | 項目定義を伴うDDL。通常Moduleの自動生成からは実行しない | [S76][S76] [S77][S77] |
| O19 | フィールド追加・削除 | PATCH `B/FileMaker_Tables/T`、DELETE `B/FileMaker_Tables/T/F` | 追加はフィールド定義配列。削除は既存データに影響 | [S78][S78] [S79][S79] |
| O20 | 索引作成・削除 | POST `B/FileMaker_Indexes/T`、DELETE `B/FileMaker_Indexes/T/F` | 作成時の本文で対象フィールドを指定 | [S80][S80] [S81][S81] |
| O21 | Webhook登録 | POST `B/Webhook.Add` | `webhook`、`tableName` が必須。`select`、`filter`、`notifySchemaChanges`、ヘッダー、失敗回数を設定可能 | [S82][S82] |
| O22 | Webhook個別・一覧取得 | GET `B/Webhook.Get(id)`、GET `B/Webhook.GetAll` | 登録IDと設定を照合 | [S83][S83] [S84][S84] |
| O23 | Webhook解除 | POST `B/Webhook.Delete(id)` | 同じ登録の再作成・二重通知を避けるため登録IDを保持 | [S85][S85] |
| O24 | Webhookテスト送信 | POST `B/Webhook.Invoke(id)` | `rowIDs` をテスト送信。実際の行変更での配送も別に試す | [S86][S86] |

**OData固有の互換性**

- `$metadata` の `TableID`・`FieldID`・`ScriptID` は不変識別子。対応する操作で `FMTID:…`・`FMFID:…`・`FMSID:…` を使える。レコードの `ROWID` はFileMakerの内部RecordIDに対応し、条件を満たす一意・必須フィールドがない表ではODataの主キーになる。`ROWMODID` の読み出しだけでは競合付き書き込みの保証にならない。[S50][S50] [S56][S56] [S72][S72] [S67][S67]
- 利用可能なシステム表は `FileMaker_Tables`、`FileMaker_Fields`、`FileMaker_BaseTables`、`FileMaker_BaseTableFields`、`FileMaker_ValueLists`、`FileMaker_ValueList_<名称>`。基底表とオカレンスを識別する。値一覧がEnumとして表れる場合もある。[S87][S87] [S02][S02] [S50][S50]
- `$format`、JSON／Atom、`IEEE754Compatible=true`（Int64・Decimalを文字列で受ける）、`Prefer: odata.maxpagesize`、`odata.continue-on-error`、`return=representation/minimal` を調査。FileMaker固有のPreferは `fmodata.basic-timestamp`、`fmodata.gmtoffset`、`fmodata.entity-ids`、`fmodata.include-specialcolumns`。サーバー時刻・利用者時刻を混同しない。[S63][S63] [S88][S88] [S53][S53]
- `$search`、ラムダの `any/all`、一部の型・地理関数は非対応。外部ODBC表、プラグイン等に依存する計算、画面トリガには直接操作時の制約がある。一般的なOData実装からサポート範囲を推測しない。[S89][S89]
- 総覧はPUTを作成・更新・添付更新・フィールド追加などにも挙げるが、各操作ページが主に記すのはPOST／PATCH。`$ref` のPUTは個別資料にも記載がある。他のPUTの新規／置換／upsertの意味は版別試験前にCLB契約へ入れない。[S63][S63] [S60][S60] [S62][S62] [S64][S64]
- Server 22.0.4のリリースノートにWebhook追加。新しい版では全削除・切り詰めで `ROWID=-1` の通知がある。`maxFailedAttempts=0` は無制限の再送。重複、再起動、通知欠落後の再同期を設計する。[S53][S53] [S90][S90] [S82][S82]

## 5. Admin APIとCloud専用API

**187操作のServer／Cloud対応と制限は[操作別対応表](03_filemaker_admin_api_matrix.md)に掲載。** 認証、サーバー、ファイル、クライアント、スケジュール、各種外部公開、証明書、認証プロバイダー、プラグイン、AI Model Server、スタンバイ、Remote Backup、Cloudアプリ配布・利用者管理を含む。業務レコードの保存にServer管理者資格は不要。[S06][S06] [S07][S07]

通常の管理APIは `/fmi/admin/api/v2` 配下。管理セッション発行は `POST /fmi/admin/api/v2/user/auth` 。Serverのトークンは最後の利用から15分。Cloudでも管理BearerとClaris IDトークンを使い分ける。同梱Admin Referenceの対象外と明記されたCloud操作は、次の公開ガイドで個別に確認した。[S18][S18] [S19][S19] [S07][S07]

| Cloud操作 | HTTP・パス | 認証・識別 | 根拠 |
|---|---|---|---|
| アプリ配布用認証 | GET `/fmws` | FMIDと `x-fms-command: authentication` で配布用セッションを確立 | [S20][S20] |
| 既存アップロード調査・アップロード先の取得・イベント取得 | GET `/fmws/Secure/{filename}` | 同一パスだがコマンドが `checkfileupload`、`getdatabaseuploadinfo`、`databaseuploadevent` | [S91][S91] [S92][S92] [S93][S93] |
| ファイル／外部コンテナのアップロード | PUT `/fmws/{返却されたURI}/{filename}` | `upload`、分割用 `appendmp`。旧 `append` は非推奨 | [S94][S94] [S95][S95] [S96][S96] |
| 配置済みAppの更新 | POST `/fmws/Secure/{filename}` | `x-fms-command: update`。照合規則を用いたAppの配布更新 | [S97][S97] [S98][S98] |
| チームに招待 | POST `/public/organizations/{teamId}/users/invite` | 管理ホスト `api-cp-global.ifmcloud.com`、Claris IDトークンをBearerで提示 | [S99][S99] |
| グループに追加 | PUT `/public/organizations/{teamId}/groups/users` | 同じ管理ホスト・認証。ファイルのレコード権限設定と区別 | [S100][S100] |

**版別Referenceの照合先**　Data APIはServerの `https://{host}:3000/fmi/data/apidoc/`、Cloudの `https://{host}/fmi/data/apidoc/`。Admin APIは `https://{host}/fmi/admin/apidoc/`。対象ServerのローカルDocumentationにも同梱。Admin各行の細かいURI・必須引数・要求／応答モデルはこの同梱版が正本。実装時は使用版を保存し、公開表の照合番号と対応づける。[S08][S08] [S07][S07]

## 6. 既存システムとの接続経路

| インターフェース | 外部から扱えるもの | CLBとの関係・適用条件 |
|---|---|---|
| ODBC／JDBC・xDBC | FileMakerをSQLのデータソースにできる。公式SQL文は SELECT、INSERT、UPDATE、DELETE、CREATE TABLE、ALTER TABLE、TRUNCATE TABLE、CREATE INDEX、DROP INDEX。カタログ／メタデータ照会と型マッピングもある | Serverとクライアントドライバーの組合せを確認。`fmxdbc` を使う。既存ポータルは読めない。Cloudが外向きに外部ODBCを参照するESSと、外部アプリがCloudをSQLデータソースにすることを区別。後者は非対応。[S101][S101] [S102][S102] [S103][S103] |
| XML Custom Web Publishing | `/fmi/xml/{grammar}.xml`。メタは `-dbnames/-layoutnames/-scriptnames/-view`、検索は `-find/-findall/-findany/-findquery`、書込は `-new/-edit/-dup/-delete`。`fmresultset`、`FMPXMLRESULT`、`FMPXMLLAYOUT` 等の文法で応答 | `fmxml` を使うServerの既存連携。コマンドごとにDB、レイアウト、ID、条件、ソート、ポータル、スクリプト等を指定。CloudはCWP非対応。[S104][S104] [S103][S103] |
| PHP Custom Web Publishing | FileMaker API for PHPの接続・メタデータ、find／compound find、追加／編集／複製／削除、関連セット・ポータル、スクリプト、コンテナ読取 | `fmphp`、PHPランタイムとライブラリの保守状況を既存環境で確認。現行Serverの資料ではPHP公開はWindows／macOS。Cloud非対応。PHPから通常のData APIを呼ぶ方式は別。[S105][S105] [S106][S106] [S103][S103] |
| FileMaker WebDirect、fmp URL | WebDirectで既存画面をブラウザー表示。`fmp://` 等でクライアントを開き、指定スクリプト・引数を渡せる | CLBから既存画面を開く用途。取得した行をCLBのグリッドにバインドするにはData API／ODataを使う。[S106][S106] [S107][S107] |
| WebビューアーJavaScript | `FileMaker.PerformScript`、`PerformScriptWithOption`、FileMaker側のWebビューアー内JavaScript実行 | FileMaker画面に埋めたWebコンテンツとの橋渡し。WebDirectは同一オリジン等の制約。[S108][S108] |
| FileMakerスクリプト内部 | `Execute FileMaker Data API` ステップの `read/metaData/create/update/delete/duplicate`。`Insert from URL` などで外部サービスを呼ぶ設計も可能 | ステップは独自セッションで実行される。スクリプト内部の `tables` メタデータ指定を、外向きHTTPの未確認ルートに読み替えない。[S109][S109] [S110][S110] |
| Claris Connect・Claris Studio | ConnectのFileMakerトリガーとレコード／検索／スクリプト等のアクション、Admin用コネクター。Studio側からFileMakerを外部データとして参照できる構成がある | Connectのフローを使う案件の補助。CLBの標準CRUDに中継を必須にしない。Studio固有のAPIは別製品。[S111][S111] [S112][S112] [S113][S113] [S114][S114] |
| Claris MCP | 接続したFileMakerの定義、検索、一覧、作成・更新・削除、対応構成のコンテナ、選択した業務スクリプトからツールを生成。開発用は接続・ツール設定・認証・コンテキストの管理 | AIエージェントにどこまで既存機能を見せるかの参考。動的なツール名を通常Moduleの永続フィールド名にしない。[S115][S115] [S116][S116] |
| プラグイン、開発・管理ツール | FileMaker内でのプラグイン、`FMDeveloperTool` によるファイル操作、管理CLI等 | 特定顧客のファイル処理・配備のための経路。HTTPでホスト上のレコードを読むAPIとは契約が異なる。[S117][S117] [S118][S118] [S06][S06] |

## 7. 接続先ごとに確定する項目

1. 製品名・ビルド・ホスト種別、対象ファイル、利用可能な版別Reference、許可された認証方式と対象アカウントを記録する。
2. 対象アカウントでレイアウト一覧・メタデータ・既知レコードを採取する。値一覧が対象行によって変わる例と、50件を超えるポータルを含める。OData利用時だけEntitySet・キー・ナビゲーションと比較する。
3. 管理者・一般利用者・他部署利用者で読み書きを比較する。Designerで候補に出たフィールドと、実行時に書き込めるフィールドを区別する。
4. 空検索、競合更新、親子の途中失敗、ファイルの途中失敗、スクリプト失敗、トークン失効を試験データで記録する。読み取ったメタデータと成功／失敗応答から、その接続で有効にする機能を決める。


## 出典

本文・表の資料番号は操作別の公式ページを指す。

- S01　[Get layout metadata](https://help.claris.com/en/data-api-guide/content/get-layout-metadata.html)
- S02　[Get list of tables](https://help.claris.com/en/odata-guide/content/get-list-of-tables.html)
- S03　[Query option $apply](https://help.claris.com/en/odata-guide/content/query-option-apply.html)
- S04　[Write FileMaker Data API calls](https://help.claris.com/en/data-api-guide/content/write-data-api-calls.html)
- S05　[Database structure and metadata](https://help.claris.com/en/odata-guide/content/database-structure-metadata.html)
- S06　[List of Admin API calls](https://help.claris.com/en/admin-api-guide/content/admin-api-calls.html)
- S07　[Admin API Reference information](https://help.claris.com/en/admin-api-guide/content/admin-api-reference.html)
- S08　[FileMaker Data API reference information](https://help.claris.com/en/data-api-guide/content/data-api-reference.html)
- S09　[Enable FileMaker Data API access](https://help.claris.com/en/data-api-guide/content/enable-access.html)
- S10　[Hosting databases for FileMaker Data API access | Claris FileMaker Server Help](https://help.claris.com/en/server-help/content/hostdb-fmdapi.html)
- S11　[Log in to a database session](https://help.claris.com/en/data-api-guide/content/log-in-database-session.html)
- S12　[Log in to a database session using an OAuth identity provider](https://help.claris.com/en/data-api-guide/content/log-in-database-session-oauth.html)
- S13　[Log in to a database session using a Claris ID account (FileMaker Cloud)](https://help.claris.com/en/data-api-guide/content/log-in-database-session-claris-id.html)
- S14　[Enable OData access in databases](https://help.claris.com/en/odata-guide/content/enable-access.html)
- S15　[Host databases for OData access](https://help.claris.com/en/odata-guide/content/host-databases-for-odata-access.html)
- S16　[Creating an authenticated connection to the host](https://help.claris.com/en/odata-guide/content/creating-authenticated-connection.html)
- S17　[Log in to a database session using an OAuth identity provider](https://help.claris.com/en/odata-guide/content/log-in-database-session-oauth-odata.html)
- S18　[Authentication for FileMaker Server](https://help.claris.com/en/admin-api-guide/content/authentication-server.html)
- S19　[Authentication for FileMaker Cloud](https://help.claris.com/en/admin-api-guide/content/authentication-cloud.html)
- S20　[Authentication for FileMaker Cloud API calls to upload or update apps](https://help.claris.com/en/admin-api-guide/content/authentication-api-upload-update.html)
- S21　[Using Claris ID for external authentication](https://help.claris.com/en/customer-console-help/content/create-fmid-token.html)
- S22　[Connect to or disconnect from a database](https://help.claris.com/en/data-api-guide/content/connect-disconnect-database.html)
- S23　[URL and data format notes](https://help.claris.com/en/data-api-guide/content/url-data-format-notes.html)
- S24　[Get a range of records](https://help.claris.com/en/data-api-guide/content/get-range-of-records.html)
- S25　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S26　[Managing subscriptions (FileMaker Cloud)](https://help.claris.com/en/customer-console-help/content/manage-subscription-cloud.html)
- S27　[Claris FileMaker Server Release Notes](https://help.claris.com/en/server-release-notes/content/index.html)
- S28　[Get product information](https://help.claris.com/en/data-api-guide/content/get-product-information.html)
- S29　[Get database names](https://help.claris.com/en/data-api-guide/content/get-database-names.html)
- S30　[Log in to an external data source](https://help.claris.com/en/data-api-guide/content/log-in-external-data-source.html)
- S31　[Validate a database session](https://help.claris.com/en/data-api-guide/content/validate-database-session.html)
- S32　[Log out of a database session](https://help.claris.com/en/data-api-guide/content/log-out-database-session.html)
- S33　[Get layout names](https://help.claris.com/en/data-api-guide/content/get-layout-names.html)
- S34　[Get script names](https://help.claris.com/en/data-api-guide/content/get-script-names.html)
- S35　[Create a record](https://help.claris.com/en/data-api-guide/content/create-record.html)
- S36　[Get a single record](https://help.claris.com/en/data-api-guide/content/get-single-record.html)
- S37　[Perform a find request](https://help.claris.com/en/data-api-guide/content/perform-find-request.html)
- S38　[Edit a record](https://help.claris.com/en/data-api-guide/content/edit-record.html)
- S39　[Duplicate a record](https://help.claris.com/en/data-api-guide/content/duplicate-record.html)
- S40　[Delete a record](https://help.claris.com/en/data-api-guide/content/delete-record.html)
- S41　[Set global field values](https://help.claris.com/en/data-api-guide/content/set-global-field-values.html)
- S42　[Upload container data](https://help.claris.com/en/data-api-guide/content/upload-container-data.html)
- S43　[Run a script](https://help.claris.com/en/data-api-guide/content/run-a-script.html)
- S44　[Run a script with another request](https://help.claris.com/en/data-api-guide/content/run-script-with-another-request.html)
- S45　[Finding text and characters](https://v-fmhelp.filemaker.com/en/pro-help/content/finding-text.html)
- S46　[Design the FileMaker Data API solution](https://help.claris.com/en/data-api-guide/content/design-app.html)
- S47　[Error responses](https://help.claris.com/en/data-api-guide/content/error-responses.html)
- S48　[FileMaker error codes](https://help.claris.com/en/pro-help/content/error-codes.html)
- S49　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S50　[Get metadata](https://help.claris.com/en/odata-guide/content/get-metadata.html)
- S51　[Request an individual record](https://help.claris.com/en/odata-guide/content/request-record.html)
- S52　[Get database names](https://help.claris.com/en/odata-guide/content/get-database-names.html)
- S53　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S54　[Request records from a table](https://help.claris.com/en/odata-guide/content/request-records-from-table.html)
- S55　[Request the number of records in a table](https://help.claris.com/en/odata-guide/content/request-number-of-records.html)
- S56　[Request an individual field value](https://help.claris.com/en/odata-guide/content/request-field-value.html)
- S57　[Request the binary value for an individual field](https://help.claris.com/en/odata-guide/content/request-field-value-binary.html)
- S58　[Navigate related tables](https://help.claris.com/en/odata-guide/content/navigate-related-tables.html)
- S59　[Request a cross join of unrelated tables](https://help.claris.com/en/odata-guide/content/request-cross-join.html)
- S60　[Create a record](https://help.claris.com/en/odata-guide/content/create-record.html)
- S61　[Delete a record](https://help.claris.com/en/odata-guide/content/delete-record.html)
- S62　[Update a record](https://help.claris.com/en/odata-guide/content/update-record.html)
- S63　[Write OData API calls](https://help.claris.com/en/odata-guide/content/write-odata-api-calls.html)
- S64　[Update record references](https://help.claris.com/en/odata-guide/content/update-record-references.html)
- S65　[Query option $count](https://help.claris.com/en/odata-guide/content/query-option-count.html)
- S66　[Query option $filter](https://help.claris.com/en/odata-guide/content/query-option-filter.html)
- S67　[Query option $select](https://help.claris.com/en/odata-guide/content/query-option-select.html)
- S68　[Query option $expand](https://help.claris.com/en/odata-guide/content/query-option-expand.html)
- S69　[Query option $orderby](https://help.claris.com/en/odata-guide/content/query-option-orderby.html)
- S70　[Query option $top and $skip](https://help.claris.com/en/odata-guide/content/query-option-top-skip.html)
- S71　[Batch requests](https://help.claris.com/en/odata-guide/content/batch-requests.html)
- S72　[Run scripts](https://help.claris.com/en/odata-guide/content/run-scripts.html)
- S73　[Create a record with a file in a container field](https://help.claris.com/en/odata-guide/content/create-record-with-container.html)
- S74　[Update a container field in a record using binary data](https://help.claris.com/en/odata-guide/content/update-record-with-container-binary-data.html)
- S75　[Update container fields in a record using base64-encoded data](https://help.claris.com/en/odata-guide/content/update-record-with-container.html)
- S76　[Create a table](https://help.claris.com/en/odata-guide/content/create-table.html)
- S77　[Delete a table](https://help.claris.com/en/odata-guide/content/delete-table.html)
- S78　[Add fields into a table](https://help.claris.com/en/odata-guide/content/add-fields-into-table.html)
- S79　[Delete a field from a table](https://help.claris.com/en/odata-guide/content/delete-field.html)
- S80　[Create a field index](https://help.claris.com/en/odata-guide/content/create-field-index.html)
- S81　[Delete an index](https://help.claris.com/en/odata-guide/content/delete-index.html)
- S82　[Create a webhook](https://help.claris.com/en/odata-guide/content/webhook-option-create.html)
- S83　[Get specified webhook data](https://help.claris.com/en/odata-guide/content/webhook-option-get.html)
- S84　[Get all webhook data](https://help.claris.com/en/odata-guide/content/webhook-option-get-all.html)
- S85　[Delete a webhook](https://help.claris.com/en/odata-guide/content/webhook-option-delete.html)
- S86　[Invoke a webhook](https://help.claris.com/en/odata-guide/content/webhook-option-invoke.html)
- S87　[FileMaker system tables](https://help.claris.com/en/sql-reference/content/filemaker-system-tables.html)
- S88　[URL and data format notes](https://help.claris.com/en/odata-guide/content/url-data-format-notes.html)
- S89　[OData unsupported features](https://help.claris.com/en/odata-guide/content/odata-unsupported-features.html)
- S90　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S91　[Check file upload](https://help.claris.com/en/admin-api-guide/content/check-file-upload.html)
- S92　[Get database upload info](https://help.claris.com/en/admin-api-guide/content/get-upload-info.html)
- S93　[Database upload event](https://help.claris.com/en/admin-api-guide/content/upload-event.html)
- S94　[Upload](https://help.claris.com/en/admin-api-guide/content/upload.html)
- S95　[Append](https://help.claris.com/en/admin-api-guide/content/append.html)
- S96　[Append multiple parts](https://help.claris.com/en/admin-api-guide/content/appendmp.html)
- S97　[API call for updating a FileMaker Cloud app](https://help.claris.com/en/admin-api-guide/content/update-api-call.html)
- S98　[Matching rules](https://help.claris.com/en/admin-api-guide/content/update-matching-rules.html)
- S99　[Invite users to a team](https://help.claris.com/en/admin-api-guide/content/invite-users-to-team.html)
- S100　[Add users to a group](https://help.claris.com/en/admin-api-guide/content/add-users-to-group.html)
- S101　[SQL statements](https://help.claris.com/en/sql-reference/content/sql-statements.html)
- S102　[Claris FileMaker ODBC and JDBC Guide](https://help.claris.com/en/odbc-jdbc-guide.pdf)
- S103　[Migrate from FileMaker Server to FileMaker Cloud](https://help.claris.com/en/cloud-getting-started-guide/content/move-databases-to-filemaker-cloud.html)
- S104　[Claris FileMaker Server 19 Custom Web Publishing Guide](https://help.claris.com/en/server-custom-web-publishing-guide.pdf)
- S105　[Claris FileMaker Server 19 Custom Web Publishing Guide](https://help.claris.com/en/server-custom-web-publishing-guide.pdf)
- S106　[Supported client applications](https://help.claris.com/en/server-installation-configuration-guide/content/supported-client-apps.html)
- S107　[Opening FileMaker Pro files using a URL](https://help.claris.com/en/pro-help/content/opening-files-url.html)
- S108　[Scripting with JavaScript in web viewers](https://help.claris.com/en/pro-help/content/scripting-javascript-in-web-viewers.html)
- S109　[Execute FileMaker Data API](https://help.claris.com/en/pro-help/content/execute-filemaker-data-api.html)
- S110　[Open Transaction](https://help.claris.com/en/pro-help/content/open-transaction.html)
- S111　[Claris FileMaker](https://help.claris.com/en/connect-reference/content/filemaker_connector.html)
- S112　[Claris FileMaker Server Admin API](https://help.claris.com/en/connect-reference/content/filemaker_admin.html)
- S113　[Connecting to Claris apps](https://help.claris.com/en/connect-help/content/connect-to-claris-and-filemaker-apps.html)
- S114　[Claris FileMaker Server Release Notes](https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html)
- S115　[Tools guide](https://help.claris.com/en/claris-mcp-help/content/tools-guide.html)
- S116　[Introduction](https://help.claris.com/en/claris-mcp-help/content/index.html)
- S117　[Enabling plug-ins](https://help.claris.com/en/server-help/content/plugins-fmse.html)
- S118　[Introduction](https://help.claris.com/en/developer-tool-guide/content/index.html)

[S01]: https://help.claris.com/en/data-api-guide/content/get-layout-metadata.html
[S02]: https://help.claris.com/en/odata-guide/content/get-list-of-tables.html
[S03]: https://help.claris.com/en/odata-guide/content/query-option-apply.html
[S04]: https://help.claris.com/en/data-api-guide/content/write-data-api-calls.html
[S05]: https://help.claris.com/en/odata-guide/content/database-structure-metadata.html
[S06]: https://help.claris.com/en/admin-api-guide/content/admin-api-calls.html
[S07]: https://help.claris.com/en/admin-api-guide/content/admin-api-reference.html
[S08]: https://help.claris.com/en/data-api-guide/content/data-api-reference.html
[S09]: https://help.claris.com/en/data-api-guide/content/enable-access.html
[S10]: https://help.claris.com/en/server-help/content/hostdb-fmdapi.html
[S11]: https://help.claris.com/en/data-api-guide/content/log-in-database-session.html
[S12]: https://help.claris.com/en/data-api-guide/content/log-in-database-session-oauth.html
[S13]: https://help.claris.com/en/data-api-guide/content/log-in-database-session-claris-id.html
[S14]: https://help.claris.com/en/odata-guide/content/enable-access.html
[S15]: https://help.claris.com/en/odata-guide/content/host-databases-for-odata-access.html
[S16]: https://help.claris.com/en/odata-guide/content/creating-authenticated-connection.html
[S17]: https://help.claris.com/en/odata-guide/content/log-in-database-session-oauth-odata.html
[S18]: https://help.claris.com/en/admin-api-guide/content/authentication-server.html
[S19]: https://help.claris.com/en/admin-api-guide/content/authentication-cloud.html
[S20]: https://help.claris.com/en/admin-api-guide/content/authentication-api-upload-update.html
[S21]: https://help.claris.com/en/customer-console-help/content/create-fmid-token.html
[S22]: https://help.claris.com/en/data-api-guide/content/connect-disconnect-database.html
[S23]: https://help.claris.com/en/data-api-guide/content/url-data-format-notes.html
[S24]: https://help.claris.com/en/data-api-guide/content/get-range-of-records.html
[S25]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S26]: https://help.claris.com/en/customer-console-help/content/manage-subscription-cloud.html
[S27]: https://help.claris.com/en/server-release-notes/content/index.html
[S28]: https://help.claris.com/en/data-api-guide/content/get-product-information.html
[S29]: https://help.claris.com/en/data-api-guide/content/get-database-names.html
[S30]: https://help.claris.com/en/data-api-guide/content/log-in-external-data-source.html
[S31]: https://help.claris.com/en/data-api-guide/content/validate-database-session.html
[S32]: https://help.claris.com/en/data-api-guide/content/log-out-database-session.html
[S33]: https://help.claris.com/en/data-api-guide/content/get-layout-names.html
[S34]: https://help.claris.com/en/data-api-guide/content/get-script-names.html
[S35]: https://help.claris.com/en/data-api-guide/content/create-record.html
[S36]: https://help.claris.com/en/data-api-guide/content/get-single-record.html
[S37]: https://help.claris.com/en/data-api-guide/content/perform-find-request.html
[S38]: https://help.claris.com/en/data-api-guide/content/edit-record.html
[S39]: https://help.claris.com/en/data-api-guide/content/duplicate-record.html
[S40]: https://help.claris.com/en/data-api-guide/content/delete-record.html
[S41]: https://help.claris.com/en/data-api-guide/content/set-global-field-values.html
[S42]: https://help.claris.com/en/data-api-guide/content/upload-container-data.html
[S43]: https://help.claris.com/en/data-api-guide/content/run-a-script.html
[S44]: https://help.claris.com/en/data-api-guide/content/run-script-with-another-request.html
[S45]: https://v-fmhelp.filemaker.com/en/pro-help/content/finding-text.html
[S46]: https://help.claris.com/en/data-api-guide/content/design-app.html
[S47]: https://help.claris.com/en/data-api-guide/content/error-responses.html
[S48]: https://help.claris.com/en/pro-help/content/error-codes.html
[S49]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S50]: https://help.claris.com/en/odata-guide/content/get-metadata.html
[S51]: https://help.claris.com/en/odata-guide/content/request-record.html
[S52]: https://help.claris.com/en/odata-guide/content/get-database-names.html
[S53]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S54]: https://help.claris.com/en/odata-guide/content/request-records-from-table.html
[S55]: https://help.claris.com/en/odata-guide/content/request-number-of-records.html
[S56]: https://help.claris.com/en/odata-guide/content/request-field-value.html
[S57]: https://help.claris.com/en/odata-guide/content/request-field-value-binary.html
[S58]: https://help.claris.com/en/odata-guide/content/navigate-related-tables.html
[S59]: https://help.claris.com/en/odata-guide/content/request-cross-join.html
[S60]: https://help.claris.com/en/odata-guide/content/create-record.html
[S61]: https://help.claris.com/en/odata-guide/content/delete-record.html
[S62]: https://help.claris.com/en/odata-guide/content/update-record.html
[S63]: https://help.claris.com/en/odata-guide/content/write-odata-api-calls.html
[S64]: https://help.claris.com/en/odata-guide/content/update-record-references.html
[S65]: https://help.claris.com/en/odata-guide/content/query-option-count.html
[S66]: https://help.claris.com/en/odata-guide/content/query-option-filter.html
[S67]: https://help.claris.com/en/odata-guide/content/query-option-select.html
[S68]: https://help.claris.com/en/odata-guide/content/query-option-expand.html
[S69]: https://help.claris.com/en/odata-guide/content/query-option-orderby.html
[S70]: https://help.claris.com/en/odata-guide/content/query-option-top-skip.html
[S71]: https://help.claris.com/en/odata-guide/content/batch-requests.html
[S72]: https://help.claris.com/en/odata-guide/content/run-scripts.html
[S73]: https://help.claris.com/en/odata-guide/content/create-record-with-container.html
[S74]: https://help.claris.com/en/odata-guide/content/update-record-with-container-binary-data.html
[S75]: https://help.claris.com/en/odata-guide/content/update-record-with-container.html
[S76]: https://help.claris.com/en/odata-guide/content/create-table.html
[S77]: https://help.claris.com/en/odata-guide/content/delete-table.html
[S78]: https://help.claris.com/en/odata-guide/content/add-fields-into-table.html
[S79]: https://help.claris.com/en/odata-guide/content/delete-field.html
[S80]: https://help.claris.com/en/odata-guide/content/create-field-index.html
[S81]: https://help.claris.com/en/odata-guide/content/delete-index.html
[S82]: https://help.claris.com/en/odata-guide/content/webhook-option-create.html
[S83]: https://help.claris.com/en/odata-guide/content/webhook-option-get.html
[S84]: https://help.claris.com/en/odata-guide/content/webhook-option-get-all.html
[S85]: https://help.claris.com/en/odata-guide/content/webhook-option-delete.html
[S86]: https://help.claris.com/en/odata-guide/content/webhook-option-invoke.html
[S87]: https://help.claris.com/en/sql-reference/content/filemaker-system-tables.html
[S88]: https://help.claris.com/en/odata-guide/content/url-data-format-notes.html
[S89]: https://help.claris.com/en/odata-guide/content/odata-unsupported-features.html
[S90]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S91]: https://help.claris.com/en/admin-api-guide/content/check-file-upload.html
[S92]: https://help.claris.com/en/admin-api-guide/content/get-upload-info.html
[S93]: https://help.claris.com/en/admin-api-guide/content/upload-event.html
[S94]: https://help.claris.com/en/admin-api-guide/content/upload.html
[S95]: https://help.claris.com/en/admin-api-guide/content/append.html
[S96]: https://help.claris.com/en/admin-api-guide/content/appendmp.html
[S97]: https://help.claris.com/en/admin-api-guide/content/update-api-call.html
[S98]: https://help.claris.com/en/admin-api-guide/content/update-matching-rules.html
[S99]: https://help.claris.com/en/admin-api-guide/content/invite-users-to-team.html
[S100]: https://help.claris.com/en/admin-api-guide/content/add-users-to-group.html
[S101]: https://help.claris.com/en/sql-reference/content/sql-statements.html
[S102]: https://help.claris.com/en/odbc-jdbc-guide.pdf
[S103]: https://help.claris.com/en/cloud-getting-started-guide/content/move-databases-to-filemaker-cloud.html
[S104]: https://help.claris.com/en/server-custom-web-publishing-guide.pdf
[S105]: https://help.claris.com/en/server-custom-web-publishing-guide.pdf
[S106]: https://help.claris.com/en/server-installation-configuration-guide/content/supported-client-apps.html
[S107]: https://help.claris.com/en/pro-help/content/opening-files-url.html
[S108]: https://help.claris.com/en/pro-help/content/scripting-javascript-in-web-viewers.html
[S109]: https://help.claris.com/en/pro-help/content/execute-filemaker-data-api.html
[S110]: https://help.claris.com/en/pro-help/content/open-transaction.html
[S111]: https://help.claris.com/en/connect-reference/content/filemaker_connector.html
[S112]: https://help.claris.com/en/connect-reference/content/filemaker_admin.html
[S113]: https://help.claris.com/en/connect-help/content/connect-to-claris-and-filemaker-apps.html
[S114]: https://v-fmhelp.filemaker.com/en/server-release-notes/content/index.html
[S115]: https://help.claris.com/en/claris-mcp-help/content/tools-guide.html
[S116]: https://help.claris.com/en/claris-mcp-help/content/index.html
[S117]: https://help.claris.com/en/server-help/content/plugins-fmse.html
[S118]: https://help.claris.com/en/developer-tool-guide/content/index.html
