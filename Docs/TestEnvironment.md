# 実物のテスト環境の作り方

実物の FileMaker Server を相手にしたテスト (`Live*Test`・`LiveFileMakerDesignerTest`) が通る環境を、何も無い状態から作る手順です (2026-12-07 時点)。
前任者の検証環境 (FileMaker Server と検証用のファイル) はリポジトリに無く、引き継いでいません。この文書の仕様は、テストのコード (`Source/Codeer.LowCode.Blazor.Connectors.FileMaker.Test` の `Live*Test`・`Harness/Live*.cs`、`DesignerTest/LiveFileMakerDesignerTest.cs`) とモック (`Source/FileMaker.Mock/mock-data.json`)・既存の文書から拾ったものです。
仕様とテストのコードが食い違ったら、テストのコードが正です (直したらこの文書も直します)。

**Claude Code へ (この文書で環境を作るときの進め方)**

- 「3. 構築の手順」を上から順に進めます。各手順の「確かめ方」が通ってから次へ進みます
- 担当者の画面 (FileMaker Pro・Admin Console・Claris の Web サイト) の操作は、担当者に見えているものを聞いてから案内します。メニューの名前・場所は版で違うことがあり、この文書にあるのは手がかりです。推測で設定を進めません
- 「前任者の設定は不明」と書いた所は、案を示して担当者と決めます。決めたことと、テストで分かったことは、この文書に書き足します
- パスワードは聞きません・表示しません・会話に貼らせません。担当者が自分の PowerShell で環境変数に入れます (「4. 接続情報の置き方」)
- 誤ったパスワードを連携用のアカウント (`clb_test`) に送りません (約 5 分ロックされる)。そうなるテストは「5.」の指示どおりに流します

## 1. この環境で何が動くようになるか

環境が無くても動くテスト (この文書は要りません):

| プロジェクト | 内容 | 件数の目安 |
|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.FileMaker.Test` (`Live` で始まるクラス以外) | HTTP の偽物とモック (`FileMaker.Mock`) が相手 | 957 件 (0.1.1 の記録) |
| `Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest` の `FileMakerDesignerTest` | モック相手のデザイナの GUI テスト | 8 件 |

この環境で動くようになるテスト (どれも `[Explicit]`・Category `Live`。指定したときだけ動きます):

| クラス | 確かめること | 要るもの | 件数の目安 (コードから数えたもの) |
|---|---|---|---|
| `LiveFileMakerTest` | 認証付きの OData・既定の TLS・1 つの表の読み書き | 表 `CLBFileMakerTest`。**作った行を消さない**ので普段は流さない | 3 件 |
| `LiveSingleTableTest` | 1 つの表で: 空の値・記号・並びとページ・In の分割・タイムスタンプ・集計・自己結合・エラーの分類・読み取り専用の列・定義のファイル・条件つきの更新 | 表 `CLBFileMakerTest` | 「アカウントの確認」「誤ったパスワードの一覧はAuthentication」を除く 26 件 (この 2 件は別に流す) |
| `LiveSchemaTest` | 値一覧・スクリプト・権限の違うアカウント・自動入力のキー・計算・楽観ロック・論理削除・オブジェクトフィールド・複合キー・ROWID の表 | モックと同じ 6 表・`StatusMaster`・アカウント | 18 件 |
| `LiveTypesTest` | 数字・日付・時刻・タイムスタンプ・真偽の細部 (実物とモックに同じ行を入れて突き合わせる) | モックと同じ表 | 64 件 |
| `LiveJoinAggregateTest` | 別の表への結合・一覧をまたぐ条件・集計 (同上) | モックと同じ表 | 35 件 |
| `LiveWriteFailureTest` | 入力値の制限の違反・一意・主キーの重複のエラーコード | 表 `Validations`・値一覧 `区分 A/B (テスト)` | 26 件 |
| `LiveLockTest` | 編集中 (ロック中) の行への書き込み | スクリプト `LockRecord` | 1 件 |
| `LiveScriptAccountTest` | スクリプトの引数と結果・ログインの確認・値一覧 | スクリプト・アカウント 9 つ・ゲストを有効にした別のファイル `CLBFileMakerGuest` | 20 件 |
| `LiveContainerTest` / `LiveContainerStorageTest` / `LiveContainerModuleTest` | オブジェクトフィールド (埋め込み・外部保存・本体を通した保存とダウンロード) | `Products.カタログ`・表 `Attachments` | 1 件 / 36 件 / 8 件 |
| `LiveCertificateTest` | 接続文字列の `CertificateThumbprint` (自己署名の証明書) | 既定の自己署名の証明書のまま・`StatusMaster` の 3 行 | 9 件 |
| `LiveLargeReadTest` | 10,000 行を超える読み出し (表を OData で作って消す) | `clb_test` が表を作って消せること。時間がかかるので最後に流す | 1 件 |
| `LiveFileMakerDesignerTest` (`DesignerTest`) | デザイナの画面からメタ情報を実物で更新 | 上の全部の表・値一覧。CLB のライセンスを登録したマシン | 1 件 |

0.1.1 の記録では、`LiveFileMakerTest` と `LiveSingleTableTest` の上の 2 件を除く実物のテストが 242 件すべて成功しています ([TODO.md](TODO.md) の 1)。件数は `[TestCase]` などの 1 つを 1 件と数えたもので、0.1.1 の記録 (TODO.md) と数件違うクラスがあります。テストの増減でも変わるので目安です。

サンプルアプリ (`Source/Example`) を実物につなぐ確認は、テストではなく手で行うものです ([Example.md](Example.md) の「実物の FileMaker Server につなぐ」)。この環境ができればその確認もできます。

## 2. 要るもの

### テストのコードが決めている前提

- **FileMaker Server は、テストを流すマシンから `https://localhost` で届くこと。** `LiveSchemaTest` などは、接続先が `localhost` (ループバック) でデータベース名が `CLBFileMakerTest` でないと、流さずに止まります (`Harness/LiveSchemaHarness.cs` の `LiveSchema.Start`・`LiveSchemaTest.Start`・`LiveCertificateTest.Start`)。別のマシンの FileMaker Server ではこのテストの多くが動きません
- **サーバーの証明書は FileMaker Server の既定の自己署名の証明書のまま。** `LiveCertificateTest` は「拇印が無ければ TLS で止まる」ことを確かめるので、OS が信頼する正式な証明書を入れると落ちます
- **ファイルは 2 つ。** `CLBFileMakerTest` (ほぼ全部のテスト) と `CLBFileMakerGuest` (ゲストを有効にしたファイル。`LiveScriptAccountTest` の 1 件だけ)
- **FileMaker Server の時刻帯は、テストを流す Windows と同じにする。** `LiveSingleTableTest` の「タイムスタンプは壁時計の今の時刻で読めて…」は、FileMaker の自動入力のタイムスタンプ (サーバーの時刻) がこの PC の今の時刻 ±10 秒に入ることを見ます

### 用意するもの

| もの | 内容 |
|---|---|
| Windows の PC | テストを流すマシン。Visual Studio 2022・.NET 8 SDK・.NET 10 SDK (準備は [Handover.md](Handover.md) の「準備」)。GUI テストは CLB のライセンスを登録したマシンで |
| FileMaker Server の評価版 | 前任者は 26.0.3 の評価版を WSL 2 の Ubuntu 24.04 で動かしました (確かめてあるのはこの組み合わせだけ)。Windows 版の FileMaker Server は確かめていません ([TODO.md](TODO.md) の 1) |
| FileMaker Pro の評価版 | 検証用のファイルを作る・直すため。Pro でファイルを開いただけでは OData は動きません (FileMaker Server でホストして初めて動く) |

入手の手がかり ([05_filemaker_odata_research_results.md](05_filemaker_odata_research_results.md) の「付録1」): Claris の FileMaker Server の製品ページの「無料評価版を試す」から用意できます。公式は Pro・Server の評価期間を 45 日と案内しています。
評価版の申し込みに要る登録・入手できる版・Linux 版のインストールの手順は、リポジトリで確かめていません。担当者に Claris の公式の案内 (製品ページ・インストールガイド) を画面で見てもらいます。

### 担当者が先に決めること

- **評価版の期限 (45 日)**: 期限が切れたら作り直しになります。期限の中でどこまで確かめるかを決めます。検証用のファイル (`.fmp12`) は手元に残しておけば、新しい評価版にアップロードし直すだけで済みます (ファイルは業務のデータを含まないので、社内の共有の置き場に置いてよいかを決めます。公開リポジトリには入れません)
- **FileMaker Server をどこで動かすか**: 前任者と同じ WSL 2 の Ubuntu か、Windows 版か (Windows 版は未確認。違いが出たら TODO.md に書く)。どちらでも、テストを流す PC の `https://localhost` で届くこと
- **版**: 入手できる版。26.0.3 でなければ、違いが出うる所 (条件つきの更新の件数のヘッダー `fmodata.affected_rows` など) を TODO.md の「まだ確かめていないもの」と見比べます
- **パスワード**: 10 個のアカウントのパスワード (「3. 手順 4」)。担当者が決めて担当者だけが持ちます
- **費用**: 評価版の費用は Claris の案内で確かめます (リポジトリには記録がありません)

## 3. 構築の手順

### 手順 1. 方針を確かめる

**担当者に聞くこと**

- 上の「担当者が先に決めること」の答え (どこで動かすか・版・期限)
- Windows の管理者の権限があるか (WSL・FileMaker Server を入れるのに要る)
- 手元に FileMaker Pro があるか・検証用のファイルを前に作ったことがあるか (作ってあれば、手順 4 の仕様と見比べて足りない所を直すだけで済みます)

**Claude Code がやること**

- リポジトリのビルドとモック相手のテストが通ることを先に確かめます ([CLAUDE.md](../CLAUDE.md) の「ビルド・テスト」)。ここが通らないと、実物で落ちても原因を切り分けられません

**確かめ方**: `dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1` (フォルダは `Source`) がすべて成功し、`Live` のクラスは流れない (Explicit)。

### 手順 2. FileMaker Server を入れる

**担当者に聞くこと**

- WSL 2 を使う場合: WSL のディストリビューションの名前 (`wsl.exe -l -v` の表示。例 `Ubuntu-24.04`)
- Claris のインストールガイドのどの手順まで進んだか・どんな画面 / メッセージが出ているか

**担当者が画面でやること**

- Claris の公式のインストールガイドに従って FileMaker Server を入れます (WSL で動かすのに要る設定も、公式の案内と担当者の環境で確かめます。この文書では確かめていません)
- 入れるときに作る Admin Console の管理者のユーザー名・パスワードは担当者が持ちます (テストでは使いません。会話にも貼りません)
- 証明書は入れ替えず、既定の自己署名の証明書のままにします
- FileMaker Server の時刻帯を Windows と同じにします (WSL の Ubuntu は既定の時刻帯が Windows と違うことがあります。直し方は担当者の環境で確かめます)

**Claude Code がやること**

- WSL 2 の場合、FileMaker Server が止まらないよう、WSL のプロセスを 1 つ動かし続けます (前任者の方法。[CLAUDE.md](../CLAUDE.md) の「実物の検証環境」): `wsl.exe -d <ディストリビューション名> -- sleep infinity` をバックグラウンドで。WSL は使っていないと止まり、FileMaker Server も一緒に止まります

**確かめ方**: Windows のブラウザで `https://localhost/` を開くと、証明書の警告が出たうえで FileMaker Server の応答が返る (担当者に見えたものを聞く)。Admin Console にログインできる。

### 手順 3. OData を有効にし、証明書の拇印を控える

**担当者が画面でやること**

- Admin Console で OData を有効にします (付録1 では **［コネクタ］→［OData］→［有効］**。版によって場所が違えば、担当者に見えている画面で探します)。Data API の有効化は要りません

**Claude Code がやること**

- 自己署名の証明書の **SHA-1** の拇印を調べます (テストの道具 `LiveEnv.CreateHandler` は SHA-1 を `:` なしの 16 進で比べるので、SHA-1 を `:` も空白も無しで使います。SHA-256 は `LiveCertificateTest` が自分で求めます)。
  [FileMaker.md](FileMaker.md) の「拇印の調べ方」の PowerShell を、ホスト名 `localhost`・`GetCertHashString('SHA1')` にして流します (証明書を受け取るだけで、パスワードは送りません)
- 拇印は秘密ではありませんが、リポジトリのファイルには書きません。環境変数 `CLB_FILEMAKER_TEST_THUMBPRINT` に入れます (「4.」。Claude Code が入れてよい)

**確かめ方**: 40 桁の 16 進の拇印が得られ、担当者がブラウザの証明書の表示で見る「拇印」(SHA-1) と一致する。

### 手順 4. 検証用のファイル `CLBFileMakerTest` を作る

**ここがいちばん大事な手順です。** テストが前提にするものを全部、下の表に並べました。名前 (表・フィールド・値一覧・スクリプト・アカウント・権限セット) は 1 文字も変えずに、大文字小文字・空白・全角半角もそのまま作ります。

FileMaker Pro のメニューの名前と場所はリポジトリで確かめていません。下の「データベースの管理」「値一覧の管理」「セキュリティの管理」「スクリプトワークスペース」「入力値の制限」「自動入力」などは FileMaker の一般的な呼び名なので、担当者の画面での名前に読み替えてもらいます。

**担当者に聞くこと**

- FileMaker Pro の版と表示の言語 (日本語版か)
- 下の表のどこまで作ったか (1 つの表ずつ・1 つの値一覧ずつ進めて、そのたびに聞く)

**担当者が画面でやること**

1. FileMaker Pro で新しいファイル `CLBFileMakerTest.fmp12` を作ります
2. 「データベースの管理」で 4-1 の表とフィールドを作ります。テーブルオカレンスの名前は表の名前と同じにします (OData の表の名前はテーブルオカレンスの名前。[CLAUDE.md](../CLAUDE.md) の「名前の対応」)。リレーションシップは要りません (コネクターは OData の関連を使いません)
3. 4-2 の値一覧・4-3 のフィールドの入力値の制限・4-4 のスクリプト・4-5 のレイアウト・4-6 のアカウントを作ります
4. 4-7 の最初のデータ (`StatusMaster` の 3 行) だけを入れます。ほかの表は空にしておきます (テストが行を作って消します)

**Claude Code がやること**

- 担当者が 1 つ作るごとに、下の表と見比べるための確認の観点 (名前・型・オプション) を短く示します
- 全部作ってアップロードした後の確かめは手順 8 で行います (OData で定義を読んで表と突き合わせる)

#### 4-1. 表とフィールド

主キーの決まり方: FileMaker は「空欄不可」と「一意 (固有の値)」の両方の入力値の制限を持つフィールドを OData の主キー (`<Key>`) にし、条件に合うフィールドが無い表は `ROWID` を使います (公式の説明。[05](05_filemaker_odata_research_results.md) の A)。
一意のフィールドが 2 つあると複合キーになり、コネクターは読み取り専用の表として扱います (`Staff`・`Validations` はわざとそうしています)。**下の表で「主キー」としたフィールド以外に、空欄不可と一意の両方を付けないでください。**

入力値の制限は、どれも「常に」確かめる・ユーザーによる上書きを許可しない、にします (`LiveWriteFailureTest` の前提)。

**表 `CLBFileMakerTest`** (`LiveSingleTableTest`・`LiveFileMakerTest` が使う。手順 8 の最初の接続の確かめにも使う)

| フィールド | 型 | オプション | テストが求めること |
|---|---|---|---|
| `主キー` | テキスト | 自動入力 `Get ( UUID )`・変更の禁止・空欄不可・一意 | 主キー。OData で読み取り専用に見える (作成で送らずに FileMaker が採番) |
| `作成情報タイムスタンプ` | タイムスタンプ | 自動入力 作成のタイムスタンプ | 作った時刻 (サーバーの壁時計) が入る |
| `作成者` | テキスト | 自動入力 作成者のアカウント名・変更の禁止 | **読み取り専用**に見え、作った行に接続のアカウント名 (`clb_test`) が入る |
| `修正情報タイムスタンプ` | タイムスタンプ | 自動入力 修正のタイムスタンプ | (テストは名前で使わない) |
| `修正者` | テキスト | 自動入力 修正者のアカウント名 | (テストは名前で使わない) |
| `Name` | テキスト | なし | 書ける唯一の列。空・記号・日本語・絵文字・改行・長い文字が入る |

この 5 つのフィールド (`主キー` 〜 `修正者`) は、日本語版の FileMaker Pro で新しい表を作ると既定で付くフィールドと同じ名前です。前任者はそれをそのまま使ったと思われます (推測。担当者の画面で既定のフィールドの名前とオプションを確かめ、上の表と違えば上の表に合わせます)。

**モックと同じ 6 表** (`mock-data.json` と同じ名前・型。`LiveSchemaTest`・`LiveTypesTest`・`LiveJoinAggregateTest`・`LiveContainer*Test`・`LiveLockTest`・`LiveWriteFailureTest` の一部・デザイナのテスト)

`Customers`

| フィールド | 型 | オプション |
|---|---|---|
| `CustomerID` | テキスト | 主キー: 空欄不可・一意。自動入力なし |
| `会社名` | テキスト | 空欄不可 |
| `Contact Name` | テキスト | なし (名前に空白) |
| `Prefecture` | テキスト | なし |
| `Status` | テキスト | 値一覧 `顧客ステータス` のメンバー (外れた値は 506 になること・空は許すこと) |
| `CreditLimit` | 数字 | なし (負の小数・15 桁の整数・小数 10 桁が往復すること) |
| `IsActive` | 数字 | なし (1 / 0 / 空) |
| `UpdatedAt` | タイムスタンプ | なし (**自動入力にしない**。テストが値を書く) |

`Products`

| フィールド | 型 | オプション |
|---|---|---|
| `ProductCode` | テキスト | 主キー: 空欄不可・一意 |
| `ProductName` | テキスト | 空欄不可 |
| `Category` | テキスト | 値一覧 `商品分類` のメンバー (外れた値は失敗すること) |
| `UnitPrice` | 数字 | なし |
| `Discontinued` | 数字 | なし |
| `発売日` | 日付 | なし |
| `カタログ` | オブジェクト | 埋め込み (データベースの中に格納) |

`Orders`

| フィールド | 型 | オプション |
|---|---|---|
| `OrderID` | 数字 | 主キー: 空欄不可・一意。自動入力 シリアル番号 (次の値 1001。テストは採番された値が 1001 以上かを見る)。**変更の禁止は付けない** (テストは 7,000 万台の値を指定して行を作る) |
| `CustomerID` | テキスト | 空欄不可 (`Customers` に無い値も入る。リレーションの制限は付けない) |
| `OrderDate` | 日付 | 空欄不可 |
| `Amount` | 数字 | なし |
| `Note` | テキスト | なし |
| `AmountWithTax` | 計算 (結果は数字) | `Round ( Amount * 1.1 ; 0 )` (Amount 123.45 → 136)。読み取り専用に見える |
| `Version` | 数字 | なし (楽観ロックの版) |
| `Deleted` | 数字 | なし (論理削除 1 / 0) |

`OrderLines`

| フィールド | 型 | オプション |
|---|---|---|
| `LineID` | テキスト | 主キー: 空欄不可・一意。自動入力 `Get ( UUID )` (返った値が GUID として読めること)。**変更の禁止は付けない** (テストは値を指定して行を作る) |
| `OrderID` | 数字 | 空欄不可 |
| `ProductCode` | テキスト | なし |
| `Quantity` | 数字 | なし |
| `UnitPrice` | 数字 | なし |
| `受け取り時刻` | 時刻 | なし |

`Staff` (行は要りません。テストは定義だけを見ます)

| フィールド | 型 | オプション |
|---|---|---|
| `StaffID` | テキスト | 空欄不可・一意 |
| `Email` | テキスト | 空欄不可・一意 (`StaffID` と合わせて**複合キー**になること = 2 つのキーで読み取り専用) |
| `氏名` | テキスト | 空欄不可 |
| `Role` | テキスト | なし |
| `IsActive` | 数字 | なし |

`Email` の「空欄不可」は前任者の設定が不明です (モックの `Email` は一意だけで、1 人が空欄)。公式の主キーの条件に合わせて両方を付ける案です。テストが求めるのは「`Staff` のキーが `StaffID` と `Email` の 2 つ」だけです。

`AuditLog` (主キーの無い表。キーは `ROWID`)

| フィールド | 型 | オプション |
|---|---|---|
| `EventTime` | タイムスタンプ | 空欄不可 (一意にしない) |
| `Action` | テキスト | 空欄不可 (一意にしない) |
| `TableName` | テキスト | なし |
| `RecordKey` | テキスト | なし |
| `StaffID` | テキスト | なし |

**テスト専用の 3 表**

`Attachments` (`LiveContainerStorageTest`・`LiveContainerModuleTest`)

| フィールド | 型 | オプション |
|---|---|---|
| `AttachmentID` | テキスト | 主キー: 空欄不可・一意 |
| `Title` | テキスト | なし |
| `埋め込み` | オブジェクト | データベースの中に格納 |
| `外部保存` | オブジェクト | データベースの外部に格納 (オープン格納) |
| `外部保存セキュア` | オブジェクト | データベースの外部に格納 (セキュア格納) |

外部格納の設定はフィールドのオプションの「格納」にあります (呼び名は担当者の画面で確かめる)。20 MB のファイルの書き込みと読み出しも確かめるので、FileMaker Server の側で大きさを絞る設定はしません。

`Validations` (`LiveWriteFailureTest`。テストは「常に」・上書き不可の前提で、実物 26.0.3 で確かめたエラーコードを期待します)

| フィールド | 型 | 入力値の制限 | 違反したときにテストが期待するコード |
|---|---|---|---|
| `ValidationID` | テキスト | 主キー: 空欄不可・一意 | (主キーの重複 504) |
| `Required` | テキスト | 空欄不可 | 作成で無い 509・更新で空 8309 |
| `UniqueText` | テキスト | 一意 (`ValidationID` と合わせて複合キーになること。空欄不可も付ける案は `Staff.Email` と同じ) | 504 |
| `RangeNumber` | 数字 | 範囲 1〜100 | 0 と 101 で 503 |
| `MaxLength` | テキスト | 最大 5 文字 | 6 文字 (英字でも日本語でも) で 511 |
| `Calculated` | テキスト | 計算式による制限 (`Aで始まる` は通り `Bで始まる` は通らない式。例 `Left ( Calculated ; 1 ) = "A"`)・カスタムメッセージあり | 507 |
| `NumberOnly` | 数字 | (前任者の設定は不明。数字のフィールドなら文字 `abc` は 8309 になる = `Customers.CreditLimit` で確かめた事実) | 8309 |
| `Kubun` | テキスト | 値一覧 `区分 A/B (テスト)` のメンバー | `Z` と `c & d` (大文字小文字違い) で 506 |

`Kubun` は、メタ情報のファイルで値一覧 `区分 A/B (テスト)` に結び付くこと (`$metadata` の注釈) もテストが確かめます。

`StatusMaster` (`LiveCertificateTest` は 3 行あることを見ます。`nodata@example.com` の確かめにも使います)

テストが求めるのは「表の名前が `StatusMaster`」「行がちょうど 3 行」だけで、フィールドの名前は決まっていません。
値一覧 `顧客ステータス` (値と表示の組) を作るには、FileMaker では「フィールドの値を使う」値一覧で 2 つのフィールド (値と表示) を持つ表が要るので、この表をその元にする案です (前任者の構成は不明。[TODO.md](TODO.md) の 1 に「フィールドの値を使う値一覧の値と表示名の組」を確かめたとある)。

| フィールド (案) | 型 | 3 行の値 |
|---|---|---|
| `StatusCode` | テキスト | `Active` / `Prospect` / `Suspended` |
| `StatusName` | テキスト | `取引中` / `見込み` / `取引停止` |

`StatusMaster` には、空欄不可と一意の両方を付けたフィールドを作らないか、1 つだけにします (2 つにすると複合キーになるだけで、テストには影響しません)。

#### 4-2. 値一覧

| 名前 | 中身 | テストが求めること |
|---|---|---|
| `顧客ステータス` | 値と表示の組: `Active`=`取引中` / `Prospect`=`見込み` / `Suspended`=`取引停止` | 値と表示の組で読める (`LiveSchemaTest.PublishedValueLists`)。案: `StatusMaster` の `StatusCode` の値を使い、2 つ目のフィールド `StatusName` も表示する |
| `商品分類` | カスタム値を この順に: `紙` / `筆記具` / `ファイル` / `事務用品` / `事務機器` | この順で読める |
| `区分 A/B (テスト)` | カスタム値: `A` / `B` / `C & D` / `E/F` | 名前に `/` `(` `)` がある (実物は名前でシステムの表を読めず、コネクターは `$metadata` の値で代える)。この 4 つの値がこの順で読める |
| `ステータス表示名のみ` | 3 つの値 | 値が 3 つある (`LiveScriptAccountTest.値一覧を読む`)。案: `StatusMaster` の値を使い、2 つ目のフィールドの値だけを表示する (名前からの推測) |
| `空の値一覧` | 値なし | 名前があり、値が 0 個 (作り方は前任者の設定が不明。カスタム値を空にできるかを担当者の画面で確かめる) |

#### 4-3. フィールドに付ける値一覧の制限

- `Customers.Status` → `顧客ステータス` のメンバー
- `Products.Category` → `商品分類` のメンバー
- `Validations.Kubun` → `区分 A/B (テスト)` のメンバー

(4-1 の表と同じ内容です。付け忘れると、値一覧の外の値が書けてしまい `RejectsValueOutsideList` などが落ちます)

#### 4-4. スクリプト

テストはスクリプトの結果 (`Exit Script` の結果。OData の応答の `resultParameter`) と終了のコード (`scriptResult.code`) を見ます。
引数の渡り方 ([CLAUDE.md](../CLAUDE.md) の「スクリプトの実行」): 引数 1 つは値そのまま、2 つ以上は JSON のオブジェクト (`{"名前": 値, ...}`) が `Get ( ScriptParameter )` に入ります。

**スクリプトの中身はリポジトリに無く、前任者が何を書いたかは分かりません。** 下の「作り方の案」は、テストが求めることから組んだもので、実物で確かめていません。手順 9 でテストを流して確かめ、通らなければ担当者と直します (通った形はこの文書に書き足します)。

| 名前 | テストが求めること | 作り方の案 (未確認) |
|---|---|---|
| `CLBIdentity` | JSON `{"accountName": アカウント名, "privilegeSetName": 権限セット名}` を返す。`MixedCase@Example.com` を小文字・大文字で入力しても `MixedCase@Example.com` を返す | `JSONSetElement ( "{}" ; [ "accountName" ; Get ( AccountName ) ; JSONString ] ; [ "privilegeSetName" ; Get ( AccountPrivilegeSetName ) ; JSONString ] )` を結果にして終わる |
| `CountOrders` | 引数 = 顧客コード。その顧客の `Orders` の行の数を返す (テストの顧客で 1 以上) | `ExecuteSQL` で `Orders` の `CustomerID` が引数と等しい行を数えて結果にする |
| `Echo` | 引数をそのまま返す (日本語と `'` を含む文字) | `Get ( ScriptParameter )` を結果にする |
| `EchoJson` | 引数の JSON のオブジェクトの各項目を持ち、さらに項目 `raw` に引数の文字そのものを入れた JSON を返す | `JSONSetElement ( Get ( ScriptParameter ) ; "raw" ; Get ( ScriptParameter ) ; JSONString )` を結果にする |
| `Ping` | `pong` を返す | 結果 `"pong"` |
| `FailScript` | 終了のコード **105** と結果 `このスクリプトは失敗します` を返す (HTTP は 200) | 105 は「レイアウトが無い」のエラー。無いレイアウトへ移動するステップでエラーにしてから結果を返して終わる形が候補 (終了のコードがどう決まるかは未確認) |
| `NoResult` | 結果を返さない (戻り値が null) | 結果を指定せずに終わる |
| `NumberResult` | `12345.678` を返す | 結果 `12345.678` |
| `Slow` | 引数 = 秒数 (3 や 8)。その秒数待ってから `done` を返す | 引数の秒数だけ待つ (サーバーで待つ方法は担当者と確かめる) → 結果 `"done"` |
| `LockRecord` | 引数 = `CustomerID`。その `Customers` の行を編集中 (レコードを開いた状態) にして 30 秒置き、確定して `released` を返す。4 秒たってもまだ終わっていないこと | `Customers` のレイアウト (4-5) へ移動 → その行を検索 → レコードを開く → 30 秒待つ → 確定 → 結果 `"released"` |
| `日本語 スクリプト (記号&付き)` | 名前に日本語・空白・`(` `)` `&` がある。エラーなく終わる (結果は問わない) | 何もしないか、適当な結果を返して終わる |

#### 4-5. レイアウト

- `LockRecord` が行を開くために、`Customers` を元にしたレイアウトが 1 つ要ります (名前はスクリプトと合わせれば自由)。ほかのテストはレイアウトを使いません (OData は表が入口)

#### 4-6. アカウントと権限セット

全部のアカウントに担当者がパスワードを付けます (`emptypw@example.com` だけは空のパスワード)。アカウント名は架空のもの (`example.com`) で、このまま使います。

| アカウント | 権限セット | 拡張アクセス権 `fmodata` | ほかに要ること | パスワードの環境変数 |
|---|---|---|---|---|
| `clb_test` | 前任者の設定は不明。案: 完全アクセス | あり | 全部の表の読み書き・削除、全部のスクリプトの実行、値一覧の読み出し、OData での表の作成と削除 (`LiveLargeReadTest` が表 `CLBBulk` を作って消す) | `CLB_FILEMAKER_TEST_PASSWORD` |
| `taro.yamada@example.com` | `営業` | あり | `Customers` を更新できる・`CLBIdentity` を実行できる | `CLB_FILEMAKER_TEST_SALES_PASSWORD` |
| `hanako.sato@example.com` | `閲覧のみ` | あり | 表示だけ (`Customers` の更新が HTTP 400 / FileMaker 9 で断られる)・`CLBIdentity` を実行できる | `CLB_FILEMAKER_TEST_READONLY_PASSWORD` |
| `nodata@example.com` | 自由 | **なし** | 正しいパスワードでも OData は HTTP 501 / 9 | `CLB_FILEMAKER_TEST_NODATA_PASSWORD` |
| `noscript@example.com` | 自由 | あり | **スクリプトを実行できない** (`CLBIdentity` が code 9)。確認用のスクリプトを使わない確認は成功する | `CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD` |
| `novaluelist@example.com` | 自由 | あり | **値一覧を読めない** (値一覧が空になる)。`CLBIdentity` は実行できる | `CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD` |
| `partial@example.com` | 自由 | あり | 見える表が **`Customers` だけ** (ほかの表はアクセスなし)。`Customers` の一部のフィールド (例 `CreditLimit`) と一部の行だけ見える (テストは表の一覧だけを確かめ、列と行は記録するだけ)。`CLBIdentity` は実行できる | `CLB_FILEMAKER_TEST_PARTIAL_PASSWORD` |
| `MixedCase@Example.com` | 自由 | あり | この大文字小文字で作る。`CLBIdentity` は実行できる | `CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD` |
| `inactive@example.com` | 自由 | あり | アカウントを**無効**にしておく (正しいパスワードでも 401 / 210) | `CLB_FILEMAKER_TEST_INACTIVE_PASSWORD` |
| `emptypw@example.com` | 自由 | あり | **空のパスワード** (実物は `$metadata` に 200 で応える) | (なし) |

「自由」としたものは、テストが権限セットの名前を見ないものです。`営業`・`閲覧のみ` は名前をテストが確かめます (`CLBIdentity` の結果)。ゲストアカウントはこのファイルでは使いません (前任者の設定は不明。有効にしない案)。

#### 4-7. 最初のデータ

- `StatusMaster` に 3 行 (4-1 の表の案の値)
- ほかの表はすべて 0 行 (前任者はテストの後に、各表 0 行・`StatusMaster` 3 行・`CLBBulk` が無いことを確かめていました)。テストは実行ごとに一意なキー (`CLBX…`・`CLB4-…`・`CLBA…`・`CLBV…`・`CLBL…`・`CLBLIVE-…` など) の行を作って消します

**確かめ方 (手順 4)**: 担当者が 4-1 〜 4-7 の表と画面を見比べて「全部ある」と答える。本当の確かめは、アップロードした後の手順 8 で OData から行います。

### 手順 5. ゲストを有効にしたファイル `CLBFileMakerGuest` を作る

`LiveScriptAccountTest.ゲストが有効なファイルでのログインの確認` だけが使います。

**担当者が画面でやること**

- 新しいファイル `CLBFileMakerGuest.fmp12` を作り、ゲストアカウントを有効にします (ゲストの権限セットは前任者の設定が不明。担当者と決める)
- アカウント `clb_test` を、`CLBFileMakerTest` と**同じパスワード**で作り、`fmodata` とスクリプトの実行を許します (テストは `CLB_FILEMAKER_TEST_PASSWORD` でこのファイルにもつなぎます)
- スクリプト `CLBIdentity` を 4-4 と同じ中身で作ります
- 表は既定のままでかまいません (テストはこのファイルの表を読みません)

**確かめ方**: テストが求めるのは、このファイルで「存在しないアカウント」「`taro.yamada@example.com` (このファイルには作らない) と誤ったパスワード」「空の名前」がどれもログインの確認に失敗し、`clb_test` が成功してアカウント名 `clb_test` を返すこと。手順 9 でテストを流して確かめます。

### 手順 6. ファイルを FileMaker Server に上げて開く

**担当者が画面でやること**

- 2 つのファイルを FileMaker Server にアップロードし、開いた状態にします (付録1 では「Server へアップロードしてファイルを開く」。FileMaker Pro からのアップロードか Admin Console からかは、担当者の画面で確かめる)
- 上げた後は、テストを流している間に FileMaker Pro で同じファイルを開いて操作しません (編集中の行はロックされて書き込みが 301 になる)

**確かめ方**: Admin Console のデータベースの一覧で、2 つのファイルが「開いている」状態に見える (担当者に聞く)。

### 手順 7. 接続情報を置く

「4. 接続情報の置き方」のとおりに、担当者が自分の PowerShell で環境変数を入れます。Claude Code は値を聞かず、入ったかどうかだけを確かめます。

**確かめ方**: Claude Code が「4.」の確かめのコマンドを流し、要る名前がすべて `True` になる。

### 手順 8. 定義を OData から読んで、手順 4 の表と突き合わせる

**Claude Code がやること**

1. まず読むだけのテスト 1 件で、つながることを確かめます (`Source` で):
   ```
   dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1 --filter "FullyQualifiedName~LiveFileMakerTest.認証付きのODataを直接読む" --logger "console;verbosity=detailed"
   ```
   失敗したら、付録1 の順 (ファイル名・ファイルが開いていること・OData の有効化・`fmodata`・表とフィールドの権限) で担当者と確かめます
2. メタ情報のファイル (表・キー・列の種類・読み取り専用・値一覧) を実物から作って、手順 4 の表と突き合わせます。
   リポジトリの外 (作業用の一時フォルダ) に小さなコンソールのプログラムを作り、`Source/Codeer.LowCode.Blazor.Connectors.FileMaker.Server` を参照して、
   `FileMakerConnection.FromDataSources` (接続文字列 = `Provider=FileMaker;Host=https://localhost;Database=CLBFileMakerTest;User=clb_test;Password=…;CertificateThumbprint=…` をユーザーの環境変数から組み立てる。表示しない) で接続を作り、
   `FileMakerMetadataFile.UpdateAsync(接続, 一時フォルダ)` を呼びます ([Example.md](Example.md) の「実物の FileMaker Server につなぐ」の 3 で案内している方法)。
   できた `ServerFiles/filemaker.<データソース名>.metadata.json` にはパスワードは入りません。形はモックから作った `Source/Example/Design/ServerFiles/filemaker.FileMaker.metadata.json` と同じです
3. 突き合わせる点:
   - 表が 10 個: `AuditLog` / `Attachments` / `CLBFileMakerTest` / `Customers` / `OrderLines` / `Orders` / `Products` / `Staff` / `StatusMaster` / `Validations` (前任者の記録も 10 表。`CLBBulk` は無いこと)
   - キー: `Staff` と `Validations` は 2 つ (複合キー)・`AuditLog` は `ROWID`・ほかの表は 4-1 の主キー 1 つ (`CLBFileMakerTest` は `主キー`)
   - 読み取り専用: `CLBFileMakerTest.主キー`・`作成者`、`Orders.AmountWithTax`
   - 種類: `カタログ`・`埋め込み`・`外部保存`・`外部保存セキュア` が `Container`、日付・時刻・タイムスタンプ・数字の列が 4-1 の型どおり
   - 列の値一覧: `Customers.Status` = `顧客ステータス`・`Products.Category` = `商品分類`・`Validations.Kubun` = `区分 A/B (テスト)`
   - 値一覧: 4-2 の 5 つ (`顧客ステータス` は値と表示の組・`区分 A/B (テスト)` は 4 つの値)
4. 違いがあれば、どこをどう直すかを担当者に示し、FileMaker Pro で直してもらいます (FileMaker Server で開いたファイルを直すときの手順は担当者の画面で確かめる)。直したら 2・3 をやり直します

**確かめ方**: 3 の点がすべて合う。

### 手順 9. テストを流す

「5. テストの流し方と期待する結果」の順に流します。落ちたテストは、テストの出力 (送った要求と応答。パスワードは記録しない) から、手順 4 のどの設定が違うかを担当者と確かめます。
スクリプト (4-4) の案が実物で違う結果になったら、通った中身をこの文書の 4-4 に書き足します。

**確かめ方**: 「5.」の表の期待どおりの件数が成功し、後片付けの確かめ (「5.」の最後) が通る。

## 4. 接続情報の置き方

接続先とパスワードは、**ユーザーの環境変数**だけに置きます。コード・設定のファイル・文書・コミットには書きません。
テストの道具 (`Harness/LiveHarness.cs` の `LiveEnv`・`LiveFileMakerDesignerTest`) は、プロセスの環境変数が無ければ Windows のユーザーの環境変数を直接読むので、入れた後に Claude Code や Visual Studio を開き直さなくても使えます。

| 環境変数 | 内容 | 既定 (無いとき) |
|---|---|---|
| `CLB_FILEMAKER_TEST_PASSWORD` | `clb_test` のパスワード (必須。無ければ実物のテストは全部飛ばされる) | なし |
| `CLB_FILEMAKER_TEST_THUMBPRINT` | 自己署名の証明書の SHA-1 の拇印 (40 桁・`:` なし) | なし (無いと TLS でつながらない。`LiveCertificateTest` は飛ばされる) |
| `CLB_FILEMAKER_TEST_HOST` | FileMaker Server の URL | `https://localhost` (変えない。`localhost` 以外では多くのテストが止まる) |
| `CLB_FILEMAKER_TEST_DATABASE` | ファイル名 | `CLBFileMakerTest` (変えない) |
| `CLB_FILEMAKER_TEST_TABLE` | `LiveSingleTableTest`・`LiveFileMakerTest` の表 | `CLBFileMakerTest` |
| `CLB_FILEMAKER_TEST_USER` | 連携用のアカウント | `clb_test` |
| `CLB_FILEMAKER_TEST_FIELD` | `LiveFileMakerTest` の文字の列 | `Name` |
| `CLB_FILEMAKER_TEST_SALES_PASSWORD` | `taro.yamada@example.com` | なし (無ければそのテストは飛ばされる。以下同じ) |
| `CLB_FILEMAKER_TEST_READONLY_PASSWORD` | `hanako.sato@example.com` | なし |
| `CLB_FILEMAKER_TEST_NODATA_PASSWORD` | `nodata@example.com` | なし |
| `CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD` | `noscript@example.com` | なし |
| `CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD` | `novaluelist@example.com` | なし |
| `CLB_FILEMAKER_TEST_PARTIAL_PASSWORD` | `partial@example.com` | なし |
| `CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD` | `MixedCase@Example.com` | なし |
| `CLB_FILEMAKER_TEST_INACTIVE_PASSWORD` | `inactive@example.com` | なし |

既定のある 5 つ (`HOST`・`DATABASE`・`TABLE`・`USER`・`FIELD`) は入れなくてかまいません。

**パスワードは担当者が入れます** (Claude Code の会話の外の、担当者が自分で開いた PowerShell で。1 つずつ):

```powershell
$s = Read-Host -AsSecureString 'CLB_FILEMAKER_TEST_PASSWORD'
[Environment]::SetEnvironmentVariable('CLB_FILEMAKER_TEST_PASSWORD', [System.Net.NetworkCredential]::new('', $s).Password, 'User')
```

拇印は秘密ではないので、Claude Code が入れてかまいません:

```powershell
[Environment]::SetEnvironmentVariable('CLB_FILEMAKER_TEST_THUMBPRINT', '<SHA-1 の拇印 40 桁>', 'User')
```

**Claude Code の確かめ** (値は出さず、あるかどうかだけ):

```powershell
'CLB_FILEMAKER_TEST_PASSWORD','CLB_FILEMAKER_TEST_THUMBPRINT','CLB_FILEMAKER_TEST_SALES_PASSWORD','CLB_FILEMAKER_TEST_READONLY_PASSWORD','CLB_FILEMAKER_TEST_NODATA_PASSWORD','CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD','CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD','CLB_FILEMAKER_TEST_PARTIAL_PASSWORD','CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD','CLB_FILEMAKER_TEST_INACTIVE_PASSWORD' |
  ForEach-Object { '{0}: {1}' -f $_, [bool][Environment]::GetEnvironmentVariable($_, 'User') }
```

Git に入らないファイルに接続情報を書くのは、次の 2 つだけです (どちらもこの環境のテストには要りません):

- デザイナのテスト (`LiveFileMakerDesignerTest`) は、テストが一時フォルダ (`%TEMP%/FileMakerDesignerTest/<guid>/Design`) の写しの `designer.settings.Development.json` に接続文字列を書き、終わりに (失敗しても) 消します。人が書くものはありません
- サンプルアプリを実物につなぐときは、リポジトリの外に写したデザインの `designer.settings.Development.json` に書きます ([Example.md](Example.md) の「実物の FileMaker Server につなぐ」。ひな形は同じ文書の「2. デザイナの設定を作る」)。アプリには環境変数 `ConnectionStrings__FileMaker` で渡します:
  ```
  Provider=FileMaker;Host=https://localhost;Database=CLBFileMakerTest;User=clb_test;Password=<パスワード>;CertificateThumbprint=<拇印>
  ```

片付けるときは、`[Environment]::SetEnvironmentVariable('<名前>', $null, 'User')` で消します。

## 5. テストの流し方と期待する結果

ビルド (`Source` で。[CLAUDE.md](../CLAUDE.md) の「ビルド・テスト」):

```
dotnet build Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1
```

流すときは `--filter` でクラス (かテスト) を選びます。`[Explicit]` のテストは選んだときだけ動きます。テストの出力 (送った要求と応答・実物の事実の記録) を見るには `--logger "console;verbosity=detailed"` を付けます。

```
dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test --no-build -m:1 --filter "FullyQualifiedName~LiveSchemaTest" --logger "console;verbosity=detailed"
```

次の順に 1 つずつ流します (どれも `NonParallelizable`。2 つを同時に流さない):

| 順 | フィルター | 期待 |
|---|---|---|
| 1 | `FullyQualifiedName~LiveFileMakerTest.認証付きのODataを直接読む` | 成功 (読むだけ) |
| 2 | `FullyQualifiedName~LiveCertificateTest` | 9 件成功 |
| 3 | `FullyQualifiedName~LiveSchemaTest` | 18 件成功 |
| 4 | `FullyQualifiedName~LiveSingleTableTest&Name!=アカウントの確認&Name!=誤ったパスワードの一覧はAuthentication` | 26 件成功 |
| 5 | `FullyQualifiedName~LiveTypesTest`・`FullyQualifiedName~LiveJoinAggregateTest` | 64 件・35 件成功 |
| 6 | `FullyQualifiedName~LiveWriteFailureTest`・`FullyQualifiedName~LiveLockTest` | 26 件・1 件成功 (`LiveLockTest` は 30 秒ほどかかる) |
| 7 | `FullyQualifiedName~LiveScriptAccountTest` | 20 件成功 |
| 8 | `FullyQualifiedName~LiveContainerTest`・`FullyQualifiedName~LiveContainerStorageTest`・`FullyQualifiedName~LiveContainerModuleTest` | 1 件・36 件・8 件成功 (`LiveContainerTest` のフィルターは後ろの 2 つにも当たるので、`FullyQualifiedName~LiveContainerTest.` と末尾に `.` を付ける) |
| 9 | `FullyQualifiedName~LiveLargeReadTest` | 1 件成功 (10,050 行を作って表ごと消す。時間がかかる) |
| 10 | デザイナのテスト (下) | 1 件成功 |

件数は「1.」と同じ目安です。件数が合わないとき・飛ばされた (Skipped) テストがあるときは、出力の理由 (環境変数が無い・`localhost` でない など) を見ます。

デザイナのテスト (WPF なので VS の MSBuild でビルド。[CLAUDE.md](../CLAUDE.md) の「GUI テスト (DesignerTest)」。デザイナの画面が立ち上がるので、流している間は担当者にマウス・キーボードに触らないよう伝えます):

```
dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.dll --filter "TestCategory=Live"
```

**別に流すもの (担当者に確かめてから)**

- `LiveSingleTableTest` の「アカウントの確認」と「誤ったパスワードの一覧はAuthentication」: `clb_test` に誤ったパスワードを送るので、重ねるとアカウントが約 5 分ロックされます (ロック中は 401 / `214` で、ほかの実物のテストも全部落ちる)。1 件ずつ、間を 5 分以上空け、流した後 5 分はほかの実物のテストを流しません
- `LiveFileMakerTest` の残り 2 件: `CLBFileMakerTest` の表に行 (`Name` が `CLB 実機テスト <日時>`) を残します。流したら、その行を手で消します

**流した後に残るもの・片付け**

- テストは作った行を終わりに消します (消せなかったらテストの失敗として出ます)。全部流した後、各表が 0 行・`StatusMaster` が 3 行・表 `CLBBulk` が無いことを確かめます。
  Claude Code は手順 8 のプログラムで、各表をコネクターの `SelectAsync` (`Limit = 1`・`IncludeTotalCount = true`) で数え、表の一覧に `CLBBulk` が無いことを見ます
- 残っていたら、キーの接頭辞 (「4-7」) からどのテストの行かを調べて、担当者と消し方を決めます (`LiveSingleTableTest` は次に流したときに、前に残った `CLBLIVE-` の行を自分で消します)
- 作業用の一時フォルダ (手順 8 のプログラム・メタ情報のファイル・`%TEMP%/FileMakerDesignerTest`) を消します
- 評価版の期限が来たら、FileMaker Server ごと消してかまいません。検証用のファイルを取っておくかは担当者が決めます

## 6. つまずく所

- **`clb_test` のロック**: 誤ったパスワードを続けて送ると約 5 分ロックされます (401 / `214`)。パスワードの入れ間違いでも起きます。ロックされたら 5 分待ってから、環境変数を入れ直します
- **WSL が止まる**: WSL 2 は使っていないと止まり、FileMaker Server も一緒に止まります。`wsl.exe -d <名前> -- sleep infinity` を動かし続けます。テストが急に `ServiceUnavailable` (つながらない) で落ち始めたら、まずこれを疑います
- **同じファイルを FileMaker Pro で触らない**: テスト中に FileMaker Pro で行を開いていると、その行への書き込みが 301 (ロック中) になります。定義を直すときは、テストを流していないときに
- **証明書**: 拇印が無い・違うと TLS で止まります (`ServiceUnavailable`・パスワードは送られない)。FileMaker Server を入れ直す・証明書を作り直すと拇印が変わるので、手順 3 をやり直します。正式な証明書を入れると `LiveCertificateTest` の「拇印なしではつながらない」が落ちます
- **`localhost` とファイル名**: `CLB_FILEMAKER_TEST_HOST` を `localhost` 以外にする・`CLB_FILEMAKER_TEST_DATABASE` を変えると、`LiveSchemaTest` などが流れずに止まります (業務のファイルに書き込まないための守り)
- **時刻帯**: FileMaker Server の時刻帯が Windows と違うと、`LiveSingleTableTest` のタイムスタンプのテストが落ちます
- **名前の違い**: 表・フィールド・値一覧・スクリプトの名前が 1 文字違うだけで、無い表 (404 / `-1020`)・無い列 (400 / `8309`)・無いスクリプト (404 / `-1029`) になります。日本語の名前・空白・全角半角・大文字小文字をそのまま作ります
- **主キーの付け間違い**: 空欄不可と一意を両方付けたフィールドが表に 2 つあると複合キーになり、コネクターはその表に書きません (`A table with a composite key cannot be written…`)。逆に 1 つも無いと `ROWID` がキーになります。手順 8 でキーを確かめます
- **自動入力のキーに「変更の禁止」**: `Orders.OrderID`・`OrderLines.LineID` に付けると、テストが値を指定して行を作れなくなります (`CLBFileMakerTest.主キー` には付ける)
- **`$count` などを手で試すとき**: 実物は `Accept: text/plain` を含む件数の要求を 400 で断り、`Id`・`Count` などの列名を `"..."` で囲まないと 400 / `-1002` で断ります ([CLAUDE.md](../CLAUDE.md) の「部品の読み替え」)。手で要求を送るより、テストかコネクターで確かめます
- **評価版の期限**: 45 日で使えなくなります。期限の近くで流したテストの失敗は、まず期限を疑います

## 7. 守ること

- **公開リポジトリです。** FileMaker Server のホスト名・アカウントのパスワード・証明書の拇印・Admin Console の資格情報を、コード・テスト・文書・コミット・テストの出力を貼ったものに入れません。例は `example.com`・`fms.example.local` と伏せ字 (`<...>`) にします
- パスワードは担当者だけが持ちます。Claude Code は聞かない・表示しない・会話に貼らせない・ファイルに書かない (デザイナのテストの一時ファイルはテストが消す)
- 検証用のファイルには架空のデータ (テストが作る行と `StatusMaster` の 3 行) だけを入れます。**業務のデータのあるファイル・実在の組織や利用者・実在のレコードを含むファイルを相手にしません** (テストは行を作って消し、表を作って消します)。テストの接続先を `localhost` の `CLBFileMakerTest` に限っているのもそのためです
- 実在の接続先・組織・利用者・レコードの情報を、ログ・TODO.md・この文書に書きません
- 実物で確かめていないことを「確認済み」と書きません。この環境で新しく分かったこと (版の違い・Windows 版での結果・スクリプトの通った中身) は、[TODO.md](TODO.md) の 1 とこの文書に書き足します
