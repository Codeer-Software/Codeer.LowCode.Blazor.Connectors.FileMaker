# FileMaker (Claris FileMaker の表をモジュールにする)

「FileMaker の顧客を一覧したい」「FileMaker のデータを画面から直したい」と言われたらこれ。
データソースが FileMaker のモジュールは、**DB のテーブルに結び付けたモジュールと同じ作り**で、読み書きの先が FileMaker Server がホストするファイルの表になる。
フィールドもスクリプトも専用のものは無い。URL・JSON・SQL を書くことも無い (FileMaker のスクリプトを実行するときだけ、スクリプト名を書く)。

FileMaker のデータソースかどうかは、データソースの `ConnectionString` が `Provider=FileMaker;` で始まることで分かる (`DataSourceType` は `Connector` と書かれている)。
扱える表は、接続のアカウントで OData に公開されている表の全部 (表を設定で並べることはしない)。要る表が無ければ、FileMaker 側のアカウントのアクセス権の問題なのでユーザーに伝える。

表の定義 (テーブルの定義) は、プロジェクトのサーバー専用ファイル (`ServerFiles/filemaker.<データソース名>.metadata.json`) から読まれる (FileMaker には取りに行かない)。
ファイル名のデータソース名は、文字 (日本語などの文字も含む)・数字・`_`・`-`・`.` 以外の文字 (空白・`/`・`:` など) が `_` になっている。
FileMaker の表が 1 つも出てこない・要る表やフィールドが無いときは、このファイルが無いか古い。
ユーザーにデザイナのメニュー **Tools > FileMaker のメタ情報を更新** を実行してもらう (このファイルを手で書き換えない)。更新したらデザインをデプロイし直してもらう (アプリも同じファイルを読む)。

## モジュールの作り方

DB のテーブルからモジュールを作るのと同じ手順 (テーブルの定義を読んで、列からフィールドを作る)。FileMaker の表がテーブル、フィールドが列として見える。

| モジュールの設定 | 書く値 |
|---|---|
| `DataSourceName` | FileMaker のデータソース名 |
| `DbTable` | 表の名前そのまま (FileMaker のテーブルオカレンス名。大文字・小文字も変えない) |
| フィールドの `DbColumn` | テーブルの定義に出てくる列名そのまま (FileMaker のフィールド名。日本語・空白を含む名前もそのまま。`会社名`・`Contact Name`) |
| Id フィールド | `DbColumn` はテーブルの定義の主キーの列 (メタ情報のファイルの `Keys`)。主キーの無い表は `ROWID` |

Id フィールドの入力:

- 主キーを FileMaker が自動入力する (シリアル番号・UUID) 表は、Id を手入力にしない (既定のまま)
- 主キーを人が決める表 (顧客コードなど) は、Id フィールドを `IsManualInput: true` にして詳細のレイアウトに置く (新規のときに入力させる)。この場合は Id を一覧に出してよい
- 主キーが複数の列の表は書き込めない。モジュールの `CanCreate` / `CanUpdate` / `CanDelete` を false にする
- 主キーの無い表の `ROWID` は FileMaker のレコード ID (読み取り専用)。ファイルの移行などで変わることがあるので、ほかのモジュールから LinkField で指す先にしない

列の型とフィールド:

| 列の型 (FileMaker のフィールド) | フィールド |
|---|---|
| 文字列 (テキスト) | TextField |
| 数値 (数字) | NumberField。はい/いいえを 1 / 0 で持つ数字の列は BooleanField |
| 日付 | DateField |
| 時刻 | TimeField |
| 日時 (タイムスタンプ) | DateTimeField。**`SaveAsUtc` は false のまま** (FileMaker のタイムスタンプは時差を持たない。壁時計の値のまま読み書きされる) |
| オブジェクト (メタ情報のファイルの `Kind` が `Container`) | FileMakerContainerField (`TypeFullName` = `Codeer.LowCode.Blazor.Connectors.FileMaker.FileMakerContainerFieldDesign`) |

- FileMaker に真偽の型は無い。BooleanField を数字の列に結ぶと、保存は 1 / 0 になる (空の列はチェックなしで表示される)。BooleanField の `Text` (チェックボックスの横の文字) を書く
- 値一覧が付いた列 (メタ情報のファイルの列に `ValueList` がある) は SelectField にする (下の「値一覧」)
- オブジェクトフィールド (ファイル・画像) は FileMakerContainerField に結ぶ (FileField・ImageField は結べない)。プロパティは `DbColumn` と `MaxFileSizeMB` (選べるファイルの上限 MB・既定 10・1 以上)。
  詳細のレイアウトに置く (ダウンロードのリンク・ファイルを選ぶ・消す)。一覧の行にはファイル名が出ない (中身もファイルの有無も読まない) ので、一覧の列にしない。
  ファイル名を一覧に出したいときは、FileMaker 側に `GetContainerAttribute ( フィールド ; "filename" )` の計算フィールドを作ってもらい TextField で出す。
  検索・並べ替え・集計の条件、検索のレイアウトには置かない (エラーになる)。スクリプトから値は読めない。ダウンロードにはアプリ側の口が要る (アプリの組み込みの話。デザインでは何もしない)。
  空のファイル (0 バイト) は選べない (入力エラー)。読み取りの権限が無いモジュール (書くだけの画面) では、保存した後も選んだファイルが「未保存」の表示のまま残る (もう一度送られることはない)
- 使う列だけをフィールドにする。フィールドにしていない列は読みも書きもしない
- 一覧には表示件数 (ページング) を付ける。件数を絞らない読み出しは上限 (データソースの `MaxRows`、既定 10000 行) を超えるとエラーになる

### 値一覧

FileMaker の値一覧は、メタ情報のファイルの `ValueLists` (値一覧の名前 `Name` と、値 `Value`・表示 `DisplayText` の並び `Values`) に入っている。
列に付いている値一覧は、その列の `ValueList` (FileMaker が示す値一覧の名前)。

- 値一覧 1 つにつき、Enum の定義 `Enums/<値一覧の名前>.enum.json` を作る。`Name` は値一覧の名前、`Members` は `Values` の順に `Name` = 値 (`Value`)、`DisplayText` = 表示 (`DisplayText` が無ければ書かない)。
  値が識別子として使えない文字 (空白・記号・数字で始まる) を含むなら、`Name` を別の識別子にして `Value` に値をそのまま書く
- 列のフィールドを SelectField にして、`EnumName` に Enum の名前を書く。保存されるのは値 (`Value`)、画面に出るのは表示
- 列の `ValueList` と `ValueLists` の名前が合わないときは、名前から推し量って結ばない。ユーザーに FileMaker 側のどの値一覧かを聞く
- 値一覧の中身は FileMaker から読み直さない (Enum の定義が正)。FileMaker で値一覧を変えたら、メタ情報を更新して Enum の定義を直す
- 値一覧が `ValueLists` に無いとき (FileMaker の版やアカウントの権限で値一覧を読めないとき、別のフィールドの値を使う値一覧) は、候補を Enum に書いて作るか、値を持つ表のモジュールを候補にした SelectField にする

### 計算フィールド (読み取り専用の列)

計算・集計・グローバルフィールド、FileMaker が読み取りだけを許している列、`ROWID` / `ROWMODID` は、テーブルの定義で読み取り専用の列 (メタ情報のファイルの `"ReadOnly": true`) になっている。
自動入力 (シリアル・UUID・作成日時など) の列は読み取り専用ではない (新規で空のままなら送らないので、FileMaker の自動入力が働く)。

- 普通のフィールド (NumberField など) を結び、**詳細・一覧のレイアウトで `IsViewOnly: true`** にする (表示だけ)
- `IsRequired` にしない。新規では空のまま送られない。値を入れて保存するとエラーになる
- 計算の結果は保存のあとで読み直すと出る (保存の前の画面では空・前の値のまま)

### 必須

FileMaker で「空欄不可」のフィールドも、列としては空を許す形で見える。必須かどうかは保存のときに FileMaker が確かめ、足りなければ保存がエラーになる。
画面で先に止めたいときは、フィールドを `IsRequired: true` にする。

### ほかの表を指す列 (外部キー)

- 相手の表のモジュールを作り、LinkField で結ぶ (`SearchCondition.ModuleName` = 相手のモジュール、`ValueVariable: "Id.Value"`、`DisplayTextVariable` = 見せる項目)。
  一覧・詳細で相手の項目 (会社名など) が出る。候補から選ばせるなら SelectField でもよい
- 外部キーの列が数字でも、LinkField で結んでよい (相手の主キーが数字の表)
- 結べるのは同じ FileMaker のデータソースのモジュール同士だけ。FileMaker のモジュールと DB のモジュールを LinkField の結合で結ばない

### 親子 (明細を親の詳細の中で編集する)

DB の親子と同じ作り。子の表に親の主キーを入れる列があれば、親のモジュールに子の一覧 (ListField) を置ける。

| 設定 | 書く値 |
|---|---|
| 子のモジュール | 子の表 (`DbTable`)。Id は子の表の主キー。親を指す列は LinkField (親のモジュールへ) にする (NumberField にしない) |
| 親の ListField の `SearchCondition` | `ModuleName` = 子のモジュール、`LimitCount` は付けない、`Condition` に `FieldVariableMatchCondition` (`SearchTargetVariable` = 子の LinkField の `Value`、`Variable: "Id.Value"`) |
| 親の ListField | 子を画面で足す・直す・消すなら `CanCreate` / `CanUpdate` / `CanDelete` を true |

- 新規の親と子を同じ保存で作れる (親を作ったあと、親の主キーが子の列に入る)
- 子の行は 1 件ずつ FileMaker に書かれる。途中で失敗したとき、そこまでに書いた行は残る (下の「保存」)

### 論理削除・楽観ロック

- 論理削除: 削除済みを 1 で持つ数字の列に、`Name: "LogicalDelete"` の BooleanField を結ぶ。新規の行は列が空のまま作られ、空は削除されていないものとして扱われる
- 楽観ロック: 版を持つ数字の列に、`Name: "OptimisticLocking"` の OptimisticLockingField (`IncrementVersion: true`) を結ぶ。
  版が同じことを条件にした 1 回の更新で書く (別の更新が先に入っていれば保存は失敗する)。新規の行は版の列が空のまま作られ、最初の更新で入る。
  `ROWMODID` は版にできない (メタ情報に列として出ないので、結ぶと保存がエラーになる)。版の数字の列が無ければ FileMaker 側に作ってもらう
- どちらもレイアウトには置かない (DB のモジュールと同じ)

## 検索・並び

使えるもの: 比較 (等しい・等しくない・大小)・部分一致・空欄・候補の中のどれか (In)・and / or / not・日付や数値の範囲・並び・ページング・件数。
LinkField の値 (相手の主キー) での検索、LinkField 越しの項目の表示もできる。

DB のモジュールと同じ書き方で使えるもの (コネクターが相手の表を先に読んで値を集める):

- LinkField 越しの項目 (`Customer.CompanyName` のような、相手の表の列。リンク先のリンクも) での検索・並び
- 子の一覧の項目での検索 (すべて含む・存在する/しない・否定も)
- 集計 (件数・重複なしの件数・合計・平均・最小・最大。軸・日付の期間の軸 (`DateGroup`)・条件・集計後の絞り込み・並び・上位の件数)。FileMaker Server 22.0.1 以降。
  行と列の 2 つの軸のクロス集計で上位の行だけを出すとき (行の合計・総計をその行の分だけで出す) も使える

件数の上限 (データソースの `MaxRows`、既定 10000) を超えるとエラーになるもの:

- LinkField 越しの項目・子の一覧の項目での検索で、相手の表に当たるレコード
- LinkField 越しの項目での並び (条件に合うレコードを全部読んで並べる)。件数の多い一覧で並べるなら、ほかの条件で絞れるようにする
- 平均・重複なしの件数を LinkField 越しの項目の軸で出す集計、LinkField 越しの項目の合計・平均・重複なしの件数 (レコードを読んで集計する)
- 上位の行だけを出すクロス集計で、選ぶための集計が上の形のとき
- 日付の項目を期間でまとめる軸 (`DateGroup`) の集計。件数・合計・最小・最大も、FileMaker で丸める前の日付 (日時) の値ごとに集計してから期間にまとめ直すので、
  「日付 (日時) の値の種類 × ほかの軸の値」の組の数が上限を超えるとエラーになる。日時 (タイムスタンプ) の項目は値の種類がほぼレコード数になるので、
  レコード数が上限を超える表では、条件で期間やレコードを絞る。平均・重複なしの件数はレコードを読んで集計する (条件に合うレコードが上限まで)

使えないもの (エラーになる):

- 列どうしの比較・JSON の列のノード・意味検索のようなフィールド独自の検索条件

LinkField そのものの列は主キーの値で並ぶ。

文字の比較と並びは FileMaker のフィールドの索引の言語 (照合順序) に従う。DB と同じ結果になるとは限らない。
LinkField 越しの項目で並べるときはコネクターが並べる (空欄は昇順で先・文字は文字コードの順) ので、FileMaker の並びとも違うことがある。

## FileMaker のスクリプトを実行する

「ボタンで FileMaker のスクリプトを動かしたい」と言われたらこれ。DB のストアドプロシージャを呼ぶのと同じ作りで、ExecuteSqlField を使う。

| 設定 | 書く値 |
|---|---|
| モジュール | `DataSourceName` = FileMaker のデータソース。表を持たない (`DbTable` なし・Id フィールドなし) 実行用のモジュールにしてよい |
| ExecuteSqlField | `Timing: "Standalone"` (既定)。`ExecuteSqlSetting.CommandType: "StoredProcedure"` |
| SQL のファイル (`<モジュール>.<フィールド>.sql`) | スクリプト名だけを書く (FileMaker のスクリプト名そのまま) |
| `ExecuteSqlSetting.Parameters` | 入力 (`DbParameterDirection` 既定 = Input) と、結果を受ける 1 つ (`DbParameterDirection: "ReturnValue"`)。`DbType` は `text` と書く (FileMaker では使われない)。パラメータの `Name` と同じ `DbColumn` のフィールドに値が出入りする |
| ボタン | SubmitButtonField (表を持たないモジュールでは、保存の代わりにスクリプトが実行される) |

- スクリプトの引数 (Get ( ScriptParameter )): 入力のパラメータが無ければ引数なし、1 つならその値、2 つ以上なら `{"パラメータ名": 値, ...}` の JSON (スクリプトでは JSONGetElement で取り出す)。1 つで値が空なら空の文字
- 引数の値はフィールドの値のまま渡る (TextField・LinkField は文字、NumberField は数値、BooleanField は 1 / 0、DateField は `yyyy-MM-dd`・TimeField は `HH:mm:ss`・DateTimeField は `yyyy-MM-ddTHH:mm:ssZ` の文字)
- スクリプトの結果 (Exit Script [ Text Result: ... ] の値) が、ReturnValue のパラメータのフィールドに入る (文字)
- スクリプトがエラーで終わる (FileMaker が返す結果のコードが 0 以外) と、保存のエラーとして画面に出る (結果の値もメッセージに出る)
- スクリプトは接続のアカウント (連携用) の権限で動く。画面のユーザーごとの権限にはならない
- 実行は 1 回だけ送る (通信が切れても送り直さない)。切れたときは、スクリプトが動いたかどうか分からないというエラーになる
- スクリプトの中で開いた画面・ダイアログは出ない (サーバーで動く)。FileMaker Server で動かせるスクリプトステップだけを使ってもらう
- SQL 文 (`CommandType` が `Sql`) は実行できない

## 保存

- **FileMaker への保存はレコード 1 件ごとに確定する。** 同じ保存の中のほかの処理が失敗しても戻らない (ロールバックしない)。
  1 回の保存で FileMaker のレコードを複数書く画面 (親と明細) や、FileMaker と DB を一緒に書く画面は、途中まで保存された状態が起こりうる。
  そろっていないと困る組み合わせは、画面 (保存の単位) を分ける
- 更新は変えたフィールドだけを送る。新規で空のフィールドは送らない (FileMaker の自動入力が効く)
- FileMaker の入力値の制限・自動入力・スクリプトトリガは FileMaker 側で動く。そこで止まれば保存がエラーになる

## やってはいけないこと

- **FileMaker のデータソースで SQL を書かない** (QueryField のモジュール、`CommandType` が `Sql` の ExecuteSqlField)。FileMaker のデータソースでは SQL を実行できない (SQL 文の ExecuteSqlField があるモジュールは保存がエラーになる)。
  ExecuteSqlField は上の「スクリプトを実行する」だけ
- **退避つきの削除 (削除したレコードを別の表へ移す設定) を FileMaker のモジュールに付けない** (削除がエラーになる)
- **DateTimeField を `SaveAsUtc: true` にしない**。FileMaker のタイムスタンプは時差を持たないので、UTC にすると 9 時間ずれる
- **計算フィールドを入力できるレイアウトに置かない** (保存がエラーになる)
- **1 回の保存で FileMaker のレコードと DB のテーブルの両方がそろって保存される前提にしない** (上の「保存」)
- **FileMaker のモジュールと DB のモジュールを LinkField の結合で結ばない**

## 扱えないもの

- オブジェクトフィールドの FileField・ImageField での表示・一覧でのファイル名の表示 (上の FileMakerContainerField と計算フィールドで代わりにする)、繰り返しフィールドの 2 つ目以降の値
- FileMaker のレイアウト・ポータル
- 値一覧の候補を FileMaker から画面のたびに読むこと (Enum の定義に写して使う)
- 上の「使えないもの」の集計・検索
- 主キーが複数の列の表への書き込み
