# TODO

これから対応する予定のもの (2026-12-04 時点)。細かい一覧は `CLAUDE.md` の「未検証・未実装」。

## 1. 実物の FileMaker で確かめる

実物は FileMaker Server 26.0.3 評価版 (WSL 2 の Ubuntu・HTTP/1.1)。実機テストは `[Explicit]` で、接続先とパスワードは環境変数で渡す (`Harness/LiveHarness.cs`)。

### 確認済み (2026-12-04 までの実測)

| 範囲 | 実測 | テスト |
|---|---|---|
| 表 1 つ・文字の列 1 つ | 一覧・件数・検索・並び・ページ・登録・更新・削除・同じ表へのリンクと一覧をまたぐ条件・集計・条件つきの更新 (文字の版の楽観ロック)・値の多い / 長い In (短い値 200 個は 1 回の要求) | `LiveFileMakerTest` / `LiveSingleTableTest` (26 件成功) |
| 型と名前 | 数字 (小数)・日付・時刻・タイムスタンプ・真偽 (数字の 1 / 0) を本体の `ModuleDataIO` から読める。日本語の列名・空白を含む列名 | `LiveSchemaTest.JapaneseNamesTypesAndTimestamps` |
| 別の表への結合・集計 | 受注 → 顧客のリンクの表示名、リンクの値を軸にした合計 | `CrossTableLinkAndGroup` |
| 自動入力・計算 | キーを送らない作成でシリアル番号 (数字)・UUID (文字) が返り、そのキーで再取得できる。計算フィールドは読み取り専用で読める (`Round(Amount*1.1;0)`) | `GeneratedKeysTaxAndLogicalDelete` |
| 楽観ロック・論理削除 | 数字の版で本体から更新 (版が上がる)・古い版は失敗して行が変わらない。論理削除は列に 1 が入り一覧から消える | `NumericOptimisticLock` / `GeneratedKeysTaxAndLogicalDelete` |
| キーの形 | 一意の列が 2 つの表は複合キーで公開され、読み取り専用と判定。`<Key>` の無い表は `ROWID` がキーで、登録 (返るキー)・再取得・更新・削除ができる | `StaffAndAuditKeyMetadata` / `AuditLogRowIdRoundTrip` |
| 値一覧 | カスタム値の順、フィールドの値を使う値一覧の値と表示名の組。値一覧の外の値の書き込みは HTTP 400 / FileMaker 506 | `PublishedValueLists` / `RejectsValueOutsideList` |
| スクリプト | 結果・日本語と引用符を含む引数・件数を返すスクリプト。エラーで終わるスクリプトは HTTP 200 で `scriptResult.code` 105 と結果の文字が返る | `PublishedScripts` |
| アカウント | 本人確認スクリプトがアカウント名とアクセス権セット名を返す。書ける権限は更新が HTTP 200、表示だけの権限は HTTP 400 / 9。`fmodata` の無いアカウントは正しいパスワードでも HTTP 501 / 9 で、確認は失敗になる | `LocalAccountPermissions` / `NoODataAccountIsRejected` |
| オブジェクトフィールド | Base64 + ファイル名の注釈で書ける。`$value` で中身・ファイル名・種類が返る。null で消え、空のフィールドは「ファイルなし」。種類の注釈が無いと、画像・PDF 以外は Base64 の文字のまま保存される (→ 注釈なしのときは `application/octet-stream` を付けて送るよう修正済み) | `BinaryContainerRoundTrip` / `ImageContainerAndClear` / `LiveContainerTest` |

| 名前の書き方 | `Id`・`Count` (大文字小文字を問わない) は `"..."` で囲まないと 400 / `-1002` → 列名はいつも囲むよう修正 | `LiveTypesTest` / `LiveJoinAggregateTest` (囲んだ要求で全部通る) |
| 数字・日付・時刻 | JSON の数値の小数は有効数字 6 桁ほどに丸まる・`IEEE754Compatible=true` で文字の数なら桁が残る (無いと 400 / 8309) → 文字で送るよう修正。負の小数・15 桁の整数の往復と一致、日付・時刻・タイムスタンプの比較・並び・In / NotIn、真偽 (1 / 0) の条件 | `LiveTypesTest` (63 件) |
| 集計 | リンク先の列の軸ですべての集計関数・空の軸・軸 2 つ・日付の期間の軸・行を選ぶ集計・集計後の条件と並びと上限・二段のリンク先の軸。`groupby` の組が 10,000 を超えると 1 回の応答は 10,000 組で続きのリンクが無い → `$orderby` + `$top` / `$skip` で分けて読むよう修正 | `LiveJoinAggregateTest` (35 件) |
| 別の表の条件 | リンク先の列での条件・否定・空・並びとページ、二段のリンク、明細 → 受注・受注 → 明細の一覧をまたぐ条件、集めた値に長い文字 | `LiveJoinAggregateTest` |
| 10,000 行を超える読み出し | 続きのリンク (`@nextLink`・`$skiptoken`) を最後までたどって全部読める | `LiveLargeReadTest` |
| 書き込みの失敗 | 作成: 必須 509・一意 504・範囲 503・最大文字数 511・計算式 507・数字のみ 8309・値一覧 506 (大文字小文字の違いも 506)。更新で必須を空にすると 8309 (作成とコードが違う)。編集中の行の更新は 301 | `LiveWriteFailureTest` (26 件) / `LiveLockTest` |
| 条件つきの更新 | 応答の本文の `value` は「更新した行のうち、更新後も条件に合う行」(条件の列を書き換えると書けても空)。`ROWMODID` は `$filter` に書け、更新のたびに 1 増える | `LiveSingleTableTest` / `LiveTypesTest` |
| スクリプト | 複数の引数 (JSON のオブジェクト)・引数の型ごとの渡り方・結果を返さない / 数値を返す・長い実行時間。名前に `(` `)` `/` `&` があると名前では 400 / `-1002` (実行されない) → `$metadata` の `FMSID:n` で呼び直すよう修正。日本語の名前は名前で呼べる | `LiveScriptAccountTest` |
| アカウント | 存在しないアカウント (要求 1 回)・大文字小文字の違うアカウント名・無効にしたアカウント (401 / 210)・スクリプトを実行できないアカウント (200 + code 9)・一部の列と行だけ見えるアカウント・ゲストが有効なファイル・空のパスワード (実物は 200) | `LiveScriptAccountTest` (19 件) |
| 値一覧 | 読めないアカウントでは値一覧なし。名前に `/` `(` `)` がある値一覧はシステムの表を名前で指せず 400 / `-1002` → `$metadata` の `EnumType` の値で代えるよう修正 | `LiveScriptAccountTest` / `LiveSchemaTest` |
| オブジェクトフィールド (細部) | 埋め込み・外部保存 (オープン / セキュア) の往復と消去・3 列を 1 要求・1〜20 MB。`$value` の `Content-Disposition` は UTF-8 のバイトのまま → 読み直すよう修正。名前の `%XX` は戻され (正しくない `%` はそのまま)、生の `'` は 400 / 8310 → `%` と `'` を `%25` / `%27` にして送るよう修正 (日本語・空白・`'`・`%` を含む名前がそのまま往復する)。`"` と `\` は `_` (`%22` / `%5C` でも同じ)、生の `/` は最後の `/` より後ろだけが名前になる (`%2F` なら `-`)。名前が無いテキストは `Untitled.txt`。`application/octet-stream` を指定しても名前が `.txt` なら `text/plain` で保存 | `LiveContainerStorageTest` (36 件) |
| 本体を通した添付 (サンプルアプリのサーバーの経路) | サンプルの Product と同じ形のモジュール (オブジェクトフィールドのフィールド・列 `カタログ`) を本体の `SubmitWithTransactionAsync` で: 作成と同時に付ける (ファイルも同じ 1 回の POST)・差し替え・消す・ほかの項目だけの更新 (保存の後の値 `{"HasFile":...}` を送っても、フィールドを送らなくても、PATCH にオブジェクトフィールドが入らずファイルが残る)。ダウンロードの入口 `FileMakerContainers.GetContainerAsync` (サンプルの `FileMakerContainersController` が呼ぶもの) が中身と名前を返す (種類は返さないので `$value` の Content-Type で確認)。ファイルの無い行 (`$value` は 204) と無い行 (`$value` を読まない) は null、フィールドの権限で読めない利用者は null で `$value` を読まない。日本語のファイル名・1 MB。`Attachments` の 3 つの保存方法を 3 フィールドで持つモジュールで、作成 (1 要求)・1 つ差し替え 1 つ消し 1 つ残す保存 (1 要求)・ほかの項目だけの更新 | `LiveContainerModuleTest` (8 件) |
| `$value` の `Accept` | `text/plain` は保存した種類によらず (テキストでも) 中身でなくファイル名の UTF-8 のバイトを `text/plain` で返す (20 バイトのテキストが 9 バイトで返ったのは名前 `probe.txt`)。`application/octet-stream` は画像・PDF では名前 (`text/plain`)、テキストと octet-stream で保存したものでは中身 (種類は `application/octet-stream`)。`*/*` (コネクター)・`application/json`・保存した種類そのものは中身を保存した種類で返す | `LiveContainerModuleTest.事実の記録_値の読み出しのAcceptごとの応答` |
| ロック中の行への書き込み | 条件なしの更新・条件つきの更新 (版・Where)・削除・本体の保存がどれも 400 / 301 の例外 (0 件 = 競合の表示にならない)。読み出しは通り、ロックが解けた後は同じ更新が通る | `LiveLockTest` |
| ログインの確認 | サンプルの `AccountController.LoginFileMaker` と同じ呼び方 (`VerifyAccountAsync`・identityScript = `CLBIdentity`) は確認済み (営業・閲覧のみ・値一覧なし・一部の表のアカウントで名前とアクセス権セット名、スクリプトを実行できないアカウントは失敗)。サンプルが使う `FromDataSources` の接続は、接続文字列に `CertificateThumbprint` が無いと OS の証明書の検証だけなので、実物の既定の自己署名の証明書には TLS でつながらず `Failed` になる (資格情報は送られない) | `LiveSchemaTest.LocalAccountPermissions` / `LiveScriptAccountTest` / `LiveContainerModuleTest.事実の記録_FromDataSourcesの接続は拇印なしでは自己署名の証明書の実物につながらない` |
| 自己署名の証明書 (`CertificateThumbprint`) | 公開の入口 `FromDataSources` の接続で、SHA-1 / SHA-256 (`:` 区切りの小文字も) の拇印なら一覧 (`StatusMaster` 3 件) と `VerifyAccountAsync` (identityScript = `CLBIdentity`) が通る。拇印なし・1 文字違う拇印は TLS で止まる (`ServiceUnavailable`・InnerException に `AuthenticationException` = パスワードは送られない) | `LiveCertificateTest` (10 件) |
| サンプルアプリのブラウザでの操作 | `Source/Example` を実物 (`CertificateThumbprint` つき) に向けて Playwright で操作 (デザインはリポジトリの外に写してメタ情報を実物から更新)。admin のログイン、顧客の作成 (値一覧の状態・日本語・小数の与信限度額がそのまま入る)・一覧・会社名と状態での検索・更新・削除、商品の作成と同時のカタログのアップロード・ダウンロード (日本語のファイル名と中身が一致)・差し替え・ほかの項目だけの更新でファイルが残る・消す ($value は 204)・削除、受注の作成 (顧客のリンク・明細 2 行・シリアル番号の採番・明細の UUID・税込金額の計算フィールド)・2 つのタブで同じ受注を更新して後のタブに競合の表示・論理削除 (`Deleted` = 1 で一覧から消える)、受注の一覧の会社名での検索、「商品から受注を探す」(明細の項目)・「顧客別の売上」(集計)・「受注件数 (スクリプト)」(`CountOrders` の結果 1)、操作ログ (ROWID の表・担当者のリンクの表示)、担当者 (複合キー = 保存・削除は分かるエラー)、FileMaker のアカウントでのログイン (`taro.yamada@example.com` で「ログイン中: 山田 太郎」・`AppUser` に行の無い `hanako.sato@example.com` と誤ったパスワードは「ログインに失敗しました」) | 2026-12-04 手動 (Playwright・テストにはしていない) |
| デザイナの画面からのメタ情報の更新 | サンプルのデザイナ (`Example/LowCodeApp.Designer`) を起動して Friendly で操作 (デザインは一時フォルダの写し・接続文字列は写しの設定に `CertificateThumbprint` つき)。Tools > FileMaker のメタ情報を更新 で成功のトーストが出て、ServerFiles のファイルが実物の定義と値一覧になる (10 表・`Staff` は複合キー・`AuditLog` は `ROWID`・値一覧 5 つで名前に記号のある `区分 A/B (テスト)` は値 A / B / C & D / E/F)。更新の後にデザイナの表の列 (型) が出て、表 `Customers` からモジュールを作れる。誤ったパスワードと止まった相手はモックで確認 (実物には送らない) | `LiveFileMakerDesignerTest` (1 件) / `FileMakerDesignerTest` (モック 7 件) |

2026-12-04 の実行結果 (2 回目・修正後): 通常テスト 823 件成功。実機テスト (`LiveFileMakerTest` と下の 2 件を除く全部) 222 件のうち 215 件成功・7 件失敗 → 7 件のうち 6 件はテストの期待 (囲んだ名前・実物の種類) と既知の制限の書き直しで成功。
残る失敗は 1 件 (`LiveContainerStorageTest.日本語と空白と記号のファイル名("a b+c%20&#=;,!.txt")`: コネクターが名前の `%` を符号化しないので、実物が `%20` を空白に戻す)。
実行後、検証用のファイルの 8 表が 0 件・ゲストのファイルの `Notes` が 2 件・`CLBBulk` が無いことを確認。

2026-12-04 の実行結果 (3 回目・ファイル名の `%` / `'` を符号化する修正の後): 通常テスト 831 件成功。実機テスト (同じ範囲) 228 件のうち 227 件成功・1 件失敗。
失敗の 1 件は `LiveSingleTableTest.タイムスタンプは壁時計の今の時刻で読めて条件と並びに使える` (サーバーの時計が PC より 1〜2 秒進んでいて、2 行目の作成時刻が「後」の境目 (PC の今 + 2 秒) に当たった。単独の再実行で成功)。
`LiveContainerStorageTest.日本語と空白と記号のファイル名` は全部成功。実行後、8 表が 0 件・ゲストのファイルの `Notes` が 2 件・`CLBBulk` が無いことを確認。

2026-12-04 の実行結果 (4 回目・本体を通した添付ほか): 通常テスト 831 件成功 (足したのは実機テストだけ)。足した `LiveContainerModuleTest` 8 件はすべて成功 (実機テストは 3 回目の 228 件と合わせて 236 件)。`LiveLockTest` (1 件) も流し直して成功。
実行後、8 表が 0 件であることを確認 (`verify_odata.ps1 -Schema` と `$count`)。

2026-12-04 の実行結果 (5 回目・接続文字列の `CertificateThumbprint`): 通常テスト 863 件成功 (足したのは `FileMakerConnectionSettingsTest` の拇印の 22 件と `CertificateThumbprintTest` の 10 件)。実機テストは `LiveCertificateTest` 10 件と `LiveContainerModuleTest.事実の記録_FromDataSourcesの接続は拇印なしでは自己署名の証明書の実物につながらない` が成功。

2026-12-04 の実行結果 (6 回目・TLS の接続を確立できないときのメッセージを分け、送り直さないようにした後): 通常テスト 863 件成功。実機テスト (同じ範囲) 242 件すべて成功 (3 回目に 1 件失敗したタイムスタンプのテストは、サーバーと PC の時計のずれの許容を広げて成功)。
続けてサンプルアプリをブラウザで実物に向けて操作 (上の表)。後片付けで画面と OData で作った行を消し、`verify_odata.ps1 -Schema` が通り 8 表が 0 件 (`StatusMaster` 3 件) であることを確認。

2026-12-05 の実行結果 (デザイナの GUI テスト `Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest` を足した): モック相手 7 件成功・実物相手 (`LiveFileMakerDesignerTest`) 1 件成功。通常テスト 863 件成功。

2026-12-05 の実行結果 (2 回目・メタ情報のファイルが無いときのデザインチェックの案内を足し、サンプルのメタ情報を今のモックに合わせた (値一覧 `区分 A/B (テスト)` の追加だけ)): モック相手 7 件成功
(ファイルが無いときは本体の「表が無い」6 件 + 案内 1 件。出力の一覧で案内の行は位置の欄が空・ダブルクリックで全体設定のタブが開きエラーにならない・Tools のメニューで更新すると 0 件)・実物相手 1 件成功。通常テスト 863 件成功。

既知の制限 (実物の事実とコネクターの今の動きをテストで固定。テスト名は `既知の制限_`): `ROWMODID` は版にできない (定義に無いので送らずに断る)・ファイル名の `"` / `\` (実物が `_` にする) と `/` (実物が最後の `/` より後ろだけを名前にする。コネクターはそのまま送る)・更新で必須を空にすると 8309 (作成は 509)・空のパスワードのアカウント (実物は通るが送らずに断る)。

実機テストで流していないもの: `LiveSingleTableTest` の「アカウントの確認」「誤ったパスワード」(誤ったパスワードを重ねると連携用のアカウントが約 5 分ロックされるため。単独では 2026-12-03 に確認済み)、`LiveFileMakerTest` (元の表に行を残すため)。

### まだ確かめていないもの

- **オブジェクトフィールド**: 参照で保存したオブジェクト・主キーがオブジェクトフィールドの表・Office などほかの種類。`text/plain` に変わる拡張子が `.txt` のほかにあるか
- **サンプルアプリの残り**: デザイナの画面 (GUI) からのデプロイ (2026-12-04 はデザイナの `deploy` コマンドで行った。画面からのメタ情報の更新は 2026-12-05 に確認済み = 上の表)・アプリの https のプロファイル・正式な証明書の FileMaker Server
- **環境**: 26.0.3 以外の版 (条件つきの更新の件数のヘッダー `fmodata.affected_rows` を返すか)、Windows 版の FileMaker Server・リバースプロキシ (URL の長さの上限)、FileMaker Cloud、
  ファイルを閉じた状態 (FileMaker Server の管理コンソールの資格情報が要る。開閉のスクリプトは `Local\FMLoginProbe` に用意済み)

複数行の条件つき更新の途中の失敗は当てはまらない (コネクターの条件つきの更新はいつもキーの一致を条件に含むので、対象は 1 行だけ)。

## 2. 知っている制限 (直さないと決めたもの)

- 読み取りの権限の無いモジュールでは、保存の後もオブジェクトフィールドに「未保存」の表示が残る (読んだ値を保存済みに読み替えると、ダイアログで編集する行で未保存のファイルを失うため)
- 一覧・詳細ではファイルの有無を読まない (ファイル名を一覧に出すなら計算フィールドで代わりにする)

## 3. 未実装

- ポータル (Data API)・繰り返しフィールド
- 利用者本人の権限での接続・FileMaker Cloud (Claris ID)・OAuth

## 4. 文書・資料

- 提案資料 (`C:\Codeer.LowCode.Blazor.Local\Proposals\FileMakerでできること.pptx`) は感想待ち
