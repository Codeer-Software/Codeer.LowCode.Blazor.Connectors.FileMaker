# FileMaker のモック

FileMaker Server が無くても、コネクターを組み込んだアプリとデザイナを動かして試すための、手元で動く FileMaker Server (OData API) の代わりです。
自分のマシンで起動し、アプリとデザイナのデータソースをモックに向けると、次の操作を通しで試せます。

- デザイナで、表からモジュールを作る (フィールドの一覧・型・必須・計算フィールド・主キー)
- 一覧・検索 (比較・部分一致・空欄・and / or / not)・並び・ページング・件数
- 新規・更新・空にする・削除と、そのときのエラー (必須・一意・知らないフィールド・型の合わない値・計算フィールドへの書き込み)
- 集計 (`$apply`)・値一覧の取り込み・スクリプトの実行・FileMaker のアカウントでのログイン (2 つ目以降のアカウント)

データはモックのプロセスの中 (メモリ) だけにあります。止めると、最初のデータに戻ります。

> **モックで動いても、実物の FileMaker Server で動くとは限りません。** 下の「実物と同じとは限らない点」を読んでください。

## 起動

.NET 8 の SDK が要ります。リポジトリのフォルダで:

```
dotnet run --project Source/FileMaker.Mock
```

`http://localhost:5082` で待ち受けます。設定を変えるとき:

```
dotnet run --project Source/FileMaker.Mock -- --urls http://localhost:5090 --data C:\work\my-mock-data.json --user demo --password demo-pass
```

| 引数 | 内容 |
|---|---|
| `--urls` | 待ち受ける URL (`;` 区切りで複数)。既定 `http://localhost:5082` |
| `--data` | 表の定義と初期データのファイル。既定はモックに付いている `mock-data.json` (架空のサンプル) |
| `--database` | ファイル名 (URL の `{db}`)。既定はデータのファイルの `database` (付属のものは `Sales`) |
| `--user` / `--password` | Basic 認証のアカウント。既定はデータのファイルの `account` (付属のものは `mock_user` / `mock-password`) |
| `--max-page-size` | 1 回の応答で返す行数の上限 (既定 10000)。超える分は `@odata.nextLink` で返します |

終了は Ctrl+C です。

## データソースの設定

起動すると、コンソールにデータソースの設定が出ます。

```json
{
  "Name": "FileMaker",
  "DataSourceType": "Connector",
  "ConnectionString": "Provider=FileMaker;Host=http://localhost:5082;Database=Sales;User=mock_user;Password=mock-password"
}
```

これをアプリの `appsettings.json` とデザイナの設定の `DataSources` にそのまま足します。コネクターの組み込みは [FileMaker.md](FileMaker.md) と同じです。

- `Host` は本来 https だけですが、このマシン自身 (`localhost`・`127.0.0.1`) に限り http を使えます
- アカウントとパスワードは架空の値です。実物の FileMaker Server のアカウントとは関係ありません

## テストから使う

モックは `MockFileMaker` (定義・データ・設定を持つ) と、HTTP に結び付ける拡張メソッド `MapMockFileMaker` に分かれています。
テストごとにインスタンスを作ると、それぞれが自分の SQLite のインメモリ接続を持ち、互いに影響しません。

```csharp
using var mock = MockFileMaker.FromJson(json);          // FromFile(path) / FromObject(匿名型など) でも作れる
mock.MaxPageSize = 3;                                    // nextLink を試すとき

var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");          // TestServer でも同じ
var app = builder.Build();
app.MapMockFileMaker(mock);
await app.StartAsync();
```

TestServer (`Microsoft.AspNetCore.TestHost`) で立てると、モックが接続を切ったとき (`DisconnectNext` / `DisconnectAfterWrite`) にクライアントへ届く例外は `HttpRequestException` ではなく `OperationCanceledException` になります。
実際の通信で接続が切れたときと同じにするには、TestServer の `CreateHandler()` を `DelegatingHandler` で包んで `HttpRequestException` に置き換えてください (例: `Source/Codeer.LowCode.Blazor.Connectors.FileMaker.Test/Harness/MockHarness.cs`)。

| メンバー | 内容 |
|---|---|
| `FromJson(string)` / `FromFile(string)` / `FromObject(object)` | `mock-data.json` の形から作る。誤りがあれば `InvalidDataException` |
| `Database` / `User` / `Password` / `PrivilegeSet` / `MaxPageSize` | 設定 (作ったあとに変えてよい)。`PrivilegeSet` は接続のアカウントの権限セットの名前 (アカウントを返すスクリプトが返す) |
| `Accounts` | 接続のアカウントのほかに入れるアカウント (`MockAccount`: `User`・`Password`・`PrivilegeSet`)。足す・消すしてよい |
| `ValueLists` / `PublishValueLists` | 値一覧 (`MockValueList`: `Name`・`Values` (`Value`・`Display`))。`PublishValueLists` を false にすると、値一覧のシステムの表を出さない (値一覧を公開しない版の代わり) |
| `Scripts` | スクリプト (`MockScript`: `Name`・`Action`・`Result`・`Code`・`Table`・`Field`)。足す・消すしてよい |
| `Tables` / `GetTable(name)` | 表の定義 (`MockTable`: `Name`・`Fields`・`Key`・`RowId`・`RowModId`・`AutoKey`・`HasPrimaryKey`。`MockField`: `Name`・`Type`・`Required`・`Unique`・`Calculation`・`IsRowId`・`IsRowModId`・`IsSystem`・`IsComputed`・`EdmType`) |
| `GetRows(table)` | 全部の行 (作った順)。値は `string` / `decimal` / `DateOnly` / `TimeOnly` / `DateTime` (壁時計) / `null`。どの表も `"ROWID"` と `"ROWMODID"` (`long`) を含む |
| `GetRow(table, key)` | 主キー (主キーの無い表は ROWID) で 1 行。無ければ `null` |
| `AddRow(table, values)` | 行を足す (POST と同じ検証・主キーの自動入力)。戻り値は主キーの値。足せなければ `InvalidOperationException` |
| `ClearRows(table)` | 表の行を全部消す |
| `Requests` / `ClearRequests()` | 受けた要求の記録 (`MockRecordedRequest`: `Method`・`PathAndQuery` (受けたまま)・`Segments`・`Query` (デコード済み)・`Body`・`Prefer`・`IfMatch`)。認証に失敗した要求・障害を仕込んだ要求も含む |
| `FailNext(status, count = 1, method = null, code = null, message = null)` | 次の count 回の要求 (method を指定すればそのメソッドだけ) に、何も実行せずに status のエラーを返す |
| `DisconnectNext(count = 1, method = null)` | 次の count 回の要求で、何も実行せずに接続を切る |
| `DelayNext(delay, count = 1, method = null)` | 次の count 回の要求を delay だけ待ってから処理する (タイムアウトを試す) |
| `FailAfterWrite(status = 500, count = 1, method = null)` | 次の count 回の書き込み (POST / PATCH / DELETE のうち成功したもの) を、実行したうえで status のエラーにする |
| `DisconnectAfterWrite(count = 1, method = null)` | 次の count 回の書き込み (成功したもの) を、実行したうえで接続を切る |
| `ClearFaults()` | 仕込んだ障害を全部取り消す |
| `HandleAsync(MockRequest)` | 要求 1 つを HTTP を通さずに処理する (`MapMockFileMaker` が使っている) |
| `MaxUrlBytes` (定数) | 受け付ける URL (パス + 問い合わせ) の長さ = 8,176 バイト。超えると 414 (実物 26.0.3 で確認) |

障害は「遅延 → 実行しない障害 → URL の長さ → 認証 → 処理 → 書いたあとの障害」の順に見ます。書き込みが検証で失敗した (400 など) 要求には、書いたあとの障害は使われません。

## 応える要求

パスはすべて `/fmi/odata/v4` の下です。どの要求も Basic 認証が要ります。
パス + 問い合わせが 8,176 バイトを超える要求は、認証の前に 414 (本文は HTML) を返します (実物 26.0.3 (Linux) で確認: 8,176 バイトまで 200・8,177 バイトから 414)。

| 要求 | 応答 |
|---|---|
| `GET /` | ファイルの一覧 (`Database` 1 つ) |
| `GET /{db}` | 表の一覧 (`{"value":[{"name","kind":"EntitySet","url"}]}`) |
| `GET /{db}/$metadata` | EDMX (XML)。下記 |
| `GET /{db}/{表}` | `$filter` / `$select` / `$orderby` / `$top` / `$skip` / `$count=true`。`{"@odata.context", "@odata.count" (指定時だけ), "value":[...], "@odata.nextLink" (続きがあるとき)}` |
| `GET /{db}/{表}?[$filter=...&]$apply=...` | 集計 (下記)。`{"@odata.context", "value":[{軸のフィールド..., "別名@type": 型, 別名: 値}]}`。ページに分けない |
| `GET /{db}/{表}/$count` | 件数だけ (`$filter` 可)。200・`text/plain`・本文は数字 (例 `12`)。`Accept` に `text/plain` があると 400・`406` (実物 26.0.3 で確認) |
| `GET /{db}/{表}(キー)` | 1 行 (`$select` 可)。無ければ 404 |
| `GET /{db}/{表}(キー)/{オブジェクトフィールド}/$value` | オブジェクトフィールドの中身。200 + バイト列 (`Content-Type` は保存した種類・`Content-Disposition` なし)。空なら 204、行が無ければ 404、オブジェクトでないフィールドは 400。`Accept` が `application/octet-stream` だけなら中身でなくファイル名を `text/plain` で返します |
| `POST /{db}/{表}` | 作成。201 + 作った行 + `Location` (主キーのある表は `{表}(キー)`、主キーの無い表は `{表}(ROWID=n)`)。`Prefer: return=minimal` なら 204・本文なし + `Preference-Applied: return=minimal` + `Location` / `OData-EntityId` (主キーのある表でも `{表}(ROWID=n)`)。`Prefer` なしの 201 + 本文 + `{表}('キー')` の Location と、minimal の 204 + `preference-applied` + `{表}(ROWID=n)` の Location は実物 26.0.3 で確認 |
| `PATCH /{db}/{表}(キー)` | 送ったフィールドだけ更新。200 + 更新後の行 (`return=minimal` なら 204)。行が無いときは下記 |
| `PATCH /{db}/{表}?$filter=...` | 条件に合う行を全部更新。200 + ヘッダー `fmodata.affected_rows: n` (0 件でも 200 で、行は作らない)。本文は返さない。`ETag` は返さず、`If-Match` は見ない (実物 26.0.3 で確認。実物の本文は `{"@context": ..., "value": []}` (コネクターは読まない)。途中で失敗したときに戻るかは未確認)。コネクターは楽観ロック・論理削除の条件が付いた更新にこれを使います |
| `DELETE /{db}/{表}(キー)` | 204。無ければ 404 (`-1023`。実物 26.0.3 で確認) |
| `DELETE /{db}/{表}?$filter=...` | 条件に合う行を全部消す。204 + ヘッダー `fmodata.affected_rows: n` (0 件でも 204)。`If-Match` は見ない (実物 26.0.3 で確認) |
| `POST /{db}/Script.{スクリプト名}` | スクリプトの実行 (下記)。200 + `{"scriptResult":{"code": 数値, "resultParameter": 文字}}` |
| `GET /{db}/FileMaker_ValueLists` | 値一覧の一覧 (下記) |
| `GET /{db}/FileMaker_ValueList_{値一覧の名前}` | 値一覧の値 (下記) |

- キーは、文字なら `Customers('C-001')` (`'` は `''`)、数字なら `Orders(1001)`。どの表も `Orders(ROWID=3)` の形で ROWID でも指せます。主キーの無い表は ROWID の数字だけ (`AuditLog(3)`) でも指せます
- PATCH で行が無いとき: `If-Match` が無ければ、URL のキー (主キーの表) と本文の値で**新しい行を作り** 201 + 作った行 + `Location` を返します。`If-Match: *` があれば 404 (`code` は `-1023`) で、行は作りません (どちらも実物 26.0.3 で確認)。キーを指す PATCH の `*` 以外の `If-Match` は 400 です (コネクターは `*` しか送りません)
- 更新するたびに、その行の ROWMODID が 1 増えます (作ったときは 0)
- `$top` が無いとき、または `--max-page-size` より大きいときは、上限の行数で切って `@odata.nextLink` (絶対 URL。`$skip` を進め、`$top` があれば残りの数にしたもの) を返します
- `$count=true` の件数は `$filter` を当てたあと・`$top` / `$skip` の前の数です
- `$orderby` の同じ値の行は作った順に並びます (毎回同じ順)。`$orderby` が無ければ作った順です
- オブジェクトフィールドは既定の応答 (`$select` なし・作成と更新の応答) に入りません。`$select` / `$filter` / `$orderby` / `$apply` に書くと 400 です
- オブジェクトフィールドへの書き込みは、作成・更新の JSON に Base64 の文字で書き、ファイル名と種類を注釈 `フィールド@com.filemaker.odata.Filename` / `フィールド@com.filemaker.odata.ContentType` で添えます。
  名前が無ければ `Untitled.png`、種類が無ければ中身の先頭 (PNG・JPEG・GIF・TIFF・PDF。ほかは `application/octet-stream`) で決めます。`null` で空にします。
  `""`・読めない Base64・ほかの注釈・オブジェクトでないフィールドの注釈・値の無い注釈は 400 です

`$apply` で受け付けるのはコネクターが送る形だけです: `groupby((f1,f2,...),aggregate(...))` か `aggregate(...)`。
`aggregate` の中は `f with 関数 as 別名` をカンマで並べたもので、関数は `sum` / `min` / `max` / `average` / `countdistinct` (`sum` / `average` は数字のフィールドだけ)。
条件は `$apply` でなく `$filter` に書きます (`$filter=...&$apply=...`。`$filter` は集計の前に当てる)。`$apply` の `filter(...)` の変換は 400 (`-1002` "Error: syntax error in URL at: 'filter'")、
`aggregate($count as N)` と `f with count as N` も 400 (`-1002`) です (どれも実物 26.0.3 で確認)。`$filter` のほかの $ オプションと一緒に送る・ほかの変換 (`compute` など) は 400 です。
行が無いとき、`aggregate(...)` だけなら 1 行 (`countdistinct` は 0・`min` / `max` は null)、`groupby` なら 0 行を返します (実物 26.0.3 で確認)。軸が空欄の行は空欄のグループになります。
集計の値は JSON の数値で、型の注釈 `"別名@type": "Edm.Decimal"` を前に付けます。`min` / `max` はフィールドの型の値で、注釈もフィールドの型 (`Edm.Date` など) です (注釈は実物 26.0.3 で確認)。

スクリプトの実行:

- 本文は空か、`{"scriptParameterValue": 値}` だけ (値は文字・数値・JSON のオブジェクト)。ほかの形は 400 (`960`)。知らないスクリプトは 404 (`-1029` "Script '名前' not found"。実物 26.0.3 で確認)
- スクリプトがすることはデータのファイルの `scripts` で決めます (下の「データのファイル」)。スクリプトがエラーで終わる (`error`) ときも HTTP は 200 で、`code` が 0 以外になります
- 書いたあとの障害 (`FailAfterWrite` / `DisconnectAfterWrite`) はスクリプトの実行にも使われます (スクリプトは実行したうえで、応答をエラーにする・切る)
- スクリプトは要求を送ったアカウントで動きます (`identity` はそのアカウントの名前と権限セットを返す)

値一覧 (FileMaker が値一覧を公開するときのシステムの表の形を、モックが決めたもの):

- `FileMaker_ValueLists`: 1 行が 1 つの値一覧。`ValueListName`・`ValueListId`・`Source` (`"Custom"`)・`ModCount`
- `FileMaker_ValueList_{名前}`: 1 行が 1 つの値。`FirstValues` (値)・`SecondValues` (表示。無ければ空欄)
- `PublishValueLists` が false のときは、どちらも 404 (`-1020`。表が無い) です。同じ名前の普通の表があれば、そちらを返します
- `$metadata` では、値一覧が付いたフィールドに注釈 `com.filemaker.odata.EnumType` (値一覧の名前) を付けます

`$filter` で受け付けるのは次だけです。これ以外 (`startswith` などの関数・`in`・`true` / `false`・算術・`$expand` / `$search` など) は 400 で拒否します。

| 書き方 | 意味 |
|---|---|
| `f eq v` / `ne` / `gt` / `ge` / `lt` / `le` | 比較。`v` の型はフィールドの型と同じでなければ 400 (タイムスタンプのフィールドと日付だけのリテラルは通す) |
| `f eq null` / `f ne null` | 空欄 / 空欄でない (`null` と比べられるのは `eq` / `ne` だけ) |
| `contains(f,'文字')` | 部分一致 (テキストのフィールドだけ)。`%` は任意の文字の並び・`_` は任意の 1 文字・`\` は次の 1 文字をそのまま (`\%` `\_` `\\` で文字)。大文字小文字・全角半角・ひらがなカタカナを区別する (実物 26.0.3 で確認) |
| `x and y` / `x or y` / `not x` / `( ... )` | 組み合わせ (`and` が `or` より先) |

- リテラル: 文字 `'...'` (`'` は `''`)・数値 `12` / `-3.5`・日付 `2026-01-31`・時刻 `09:30:00`・タイムスタンプ `2026-01-31T09:30:00Z` (小数秒も可)。
  実物 26.0.3 と同じく、長さ 0 の文字 `''` は 400 (`-1002` "Error: parse failure in URL at: ..."。`contains(f,'')` も)、タイムスタンプは `Z` で終わるものだけで、時差つき (`+09:00`)・`Z` なしは 400 (`-1002`)。
  タイムスタンプのフィールドと日付だけのリテラル (`2026-01-31`) は実物で通るので通します (比べ方は未確認。モックは 0:00 の日時として比べる)
- フィールド名: 英数字と `_` だけの名前はそのまま、それ以外 (日本語・空白など) は `"会社名"` のように `"` で囲む。`$select` / `$orderby` も同じ
- URL の符号化: `$select` / `$orderby` / `$filter` / `$apply` の区切りのカンマ・日時の値のコロンを `%2C` / `%3A` に符号化すると 400 です (`$select` / `$orderby` のカンマは `8309` (カンマごと 1 つの名前と読む)、関数の引数のカンマ・日時のコロンは `-1002`)。
  文字の値 (`'...'`) と `"..."` で囲んだ名前の中は符号化しても通ります (実物 26.0.3 で確認)。モックの `@odata.nextLink` もカンマとコロンを符号化しません (実物の nextLink の綴りは未確認)
- 空欄の比較は SQL と同じ意味です (`Status ne 'Active'` と `not (Status eq 'Active')` は Status が空欄の行を返さない。実物 26.0.3 で確認)
- 項の数: `or` / `and` をいくつ並べても受け付けます (長さの上限は URL の 8,176 バイトだけ)。モックは同じ演算子の並びを SQLite の 1 つの括弧に平らにして渡します (入れ子の括弧にすると、値の多い `or` で SQLite が `parser stack overflow` で断るため)。実物に項の数の上限があるかは確かめていません (230 個の `or` が通ることは確認済み)
- 比較・並びは文字コード順 (大文字小文字・全角半角・ひらがなカタカナを区別する) で、並びで空欄は昇順の最初・降順の最後です (実物 26.0.3 で確認)
- フィールド名・表名は大文字・小文字を区別します。ファイル名 (`{db}`) とアカウント名は区別しません

`$metadata` の形 (公開されている FileMaker の `$metadata` の形に合わせています):

```xml
<Schema Namespace="com.filemaker.odata.Sales.fmp12">
  <EntityType Name="Orders_">
    <Annotation Term="com.filemaker.odata.TableID" String="FMTID:1065091" />
    <Key><PropertyRef Name="OrderID" /></Key>
    <Property Name="OrderID" Type="Edm.Decimal" Nullable="false">
      <Annotation Term="com.filemaker.odata.FieldID" String="FMFID:3001" />
      <Annotation Term="com.filemaker.odata.AutoGenerated" Bool="true" />
    </Property>
    <Property Name="AmountWithTax" Type="Edm.Decimal">
      <Annotation Term="com.filemaker.odata.FieldID" String="FMFID:3006" />
      <Annotation Term="com.filemaker.odata.Calculation" Bool="true" />
      <Annotation Term="Org.OData.Core.V1.Permissions">
        <EnumMember>Org.OData.Core.V1.Permission/Read</EnumMember>
      </Annotation>
    </Property>
    ...
    <Annotation Term="com.filemaker.odata.BestRowID" String="ROWID" />
    <Annotation Term="com.filemaker.odata.RowVersion" String="ROWMODID" />
  </EntityType>
  <EntityType Name="AuditLog_">
    <!-- 主キーの無い表は Key を書かない -->
    ...
  </EntityType>
  <EntityContainer Name="Sales.fmp12">
    <EntitySet Name="Orders" EntityType="com.filemaker.odata.Sales.fmp12.Orders_">
      <Annotation Term="Org.OData.Core.V1.ResourcePath" String="Orders" />
    </EntitySet>
  </EntityContainer>
</Schema>
```

- 型の名前は表名に `_` を付けたもので、表名とは一致しません。集合 (EntitySet) は名前空間つきの `EntityType` 属性で型を指します
- 主キーの無い表は Key を書きません。`ROWID` / `ROWMODID` はどの表でも Property に並べません
- `Nullable="false"` は必須のフィールドだけに付けます
- `ROWID` / `ROWMODID` は既定の応答 (`$select` なし) に入りません。主キーの無い表でも同じです。`$select` に書くと返り、`$filter` / `$orderby` にも書けます

エラーは `{"error":{"code":"...","message":"..."}}` です (無いファイルの `$metadata` だけ XML。下の表)。「実物」の列は、実物 26.0.3 で同じ HTTP のステータス・code を確かめたもの (✓) です。

| HTTP | code | いつ | 実物 |
|---|---|---|---|
| 401 | `212` | 認証に失敗した (`WWW-Authenticate: Basic` つき。どのアカウントにも合わない・パスワードが違う)。message は `(212): Invalid account/password` | ✓ |
| 404 | `-1029` | スクリプトが無い (`Script '名前' not found`) | ✓ |
| 501 | `802` | ファイル (`{db}`) が無い (`(802): Unable to open file`)。`$metadata` では XML `<m:error xmlns:m="http://docs.oasis-open.org/odata/ns/metadata"><m:code>802</m:code><m:message>...</m:message></m:error>` | ✓ |
| 404 | `-1020` | 表が無い (`Table '名前' not defined in database`) | ✓ |
| 404 | `101` | キーの行が無い (GET) | |
| 404 | `-1023` | `If-Match: *` を付けた PATCH と、DELETE で、キーの行が無い (`Specified record to be updated not found` / `... deleted not found`) | ✓ |
| 400 | `8309` | 知らないフィールド (`$filter` / `$select` / `$orderby` / `$apply`。`The field named '名前' does not exist in a specified table (9)`)・`$select` / `$orderby` の区切りのカンマを `%2C` にした | ✓ |
| 400 | `-1002` | URL の構文の誤り: 長さ 0 の文字のリテラル・`$apply` の `filter(...)`・`count` / `$count` の集計・時差つきや `Z` の無いタイムスタンプ・関数の引数のカンマや日時のコロンを `%2C` / `%3A` にした | ✓ |
| 414 | (本文は HTML) | パス + 問い合わせが 8,176 バイトを超える | ✓ |
| 400 | `102` | 知らないフィールド (作成・更新の本文) | |
| 400 | `960` | 対応していない構文・クエリ・パス、JSON の誤り、キーの型の違い、キーを指す PATCH の `*` 以外の `If-Match` | |
| 400 | `201` | 計算フィールド・ROWID・ROWMODID に書こうとした | |
| 400 | `509` | 必須のフィールドが空欄 | |
| 400 | `504` | 一意のフィールドの値が重なる | |
| 400 | `500` / `501` / `502` | 型の合わない値 (日付とタイムスタンプ / 時刻 / 数字) | |
| 405 | `960` | 対応していないメソッド (PUT など) | |

## データのファイル (mock-data.json)

```json
{
  "database": "Sales",
  "account": { "user": "mock_user", "password": "mock-password", "privilegeSet": "[Full Access]" },
  "accounts": [
    { "user": "taro.yamada@example.com", "password": "taro-password", "privilegeSet": "営業" }
  ],
  "maxPageSize": 10000,
  "valueLists": {
    "顧客ステータス": [ { "value": "Active", "display": "取引中" }, { "value": "Prospect", "display": "見込み" } ],
    "商品分類": [ "紙", "筆記具" ]
  },
  "scripts": {
    "CLBIdentity": { "action": "identity" },
    "CountOrders": { "action": "count", "table": "Orders", "field": "CustomerID" },
    "FailScript": { "action": "error", "code": 3, "result": "このスクリプトは失敗します" }
  },
  "tables": {
    "Orders": {
      "key": "OrderID",
      "autoKey": "serial",
      "fields": {
        "OrderID": "number",
        "CustomerID": { "type": "text", "required": true },
        "OrderDate": { "type": "date", "required": true },
        "Amount": "number",
        "AmountWithTax": { "type": "number", "calculation": "round([Amount] * 1.1)" }
      },
      "rows": [
        { "OrderID": 1001, "CustomerID": "C-001", "OrderDate": "2025-01-01", "Amount": 1200 }
      ]
    },
    "AuditLog": {
      "fields": { "EventTime": "timestamp", "Action": "text" },
      "rows": [ { "EventTime": "2026-10-01T08:00:00Z", "Action": "Create" } ]
    }
  }
}
```

- `tables` のキーが表名 (EntitySet 名)、`fields` のキーがフィールド名 (日本語・空白も可。`"` は使えない。`ROWID` / `ROWMODID` と `__` で始まる名前は使えない)
- フィールドは `{ "type", "required", "unique", "calculation", "valueList" }` か、種類だけを `"text"` のように書く。`valueList` はフィールドに付ける値一覧の名前 (`valueLists` にあるもの)
- `accounts`: 接続のアカウント (`account`) のほかに入れるアカウント。どのアカウントでも読み書きでき、アクセス権の違いはありません。`privilegeSet` は省略すると `[Full Access]`
- `valueLists`: 値一覧の名前 → 値の並び。値は `"値"` か `{ "value": "値", "display": "表示" }`
- `scripts`: スクリプトの名前 → することの設定

| `action` | すること (`resultParameter` に返すもの) |
|---|---|
| `result` (省略時) | `result` の文字を返す |
| `echo` | 引数をそのまま返す (オブジェクトは JSON の文字) |
| `identity` | 要求のアカウントの `{"accountName": ..., "privilegeSetName": ...}` |
| `error` | `code` (0 以外。必須) で終わり、`result` を返す |
| `count` | `table` の行の数を返す。`field` があれば、そのフィールドが引数と等しい行の数 |
- `key`: 主キーのフィールド (必須・一意になる)。書かなければ主キーの無い表 (キーは ROWID)
- `autoKey`: 主キーの自動入力。`serial` (数字。いちばん大きい値の次から振る) / `uuid` (テキスト。大文字の UUID)。作成で主キーを送らない (または null) と振られます。送ればその値を使います
- `calculation`: 計算フィールド。SQLite の式で、フィールドは `[名前]` で書きます。書き込めず、`$metadata` に Calculation と Permissions (Read) の注釈が付きます
- `rows` の値の書き方は要求の本文と同じです。ROWID はどの表も 1 から順に振られます (ROWMODID は 0 から)
- ファイルに誤りがあると、起動のときにどこが違うかを出して止まります。コメント (`//`) と末尾のカンマは書けます

| type | OData の型 | 値の書き方 (rows と要求の本文) |
|---|---|---|
| `text` | `Edm.String` | `"文字"`。`""` は空欄 (null) として持つ |
| `number` | `Edm.Decimal` | `12` / `12.5` (JSON の数値。文字列は不可) |
| `date` | `Edm.Date` | `"2026-03-04"` |
| `time` | `Edm.TimeOfDay` | `"09:30:00"` |
| `timestamp` | `Edm.DateTimeOffset` | `"2026-03-04T05:06:07Z"`。`+09:00` のような時差が付いても、時差は捨てて壁時計の値 (05:06:07) で持ちます。応答はいつも `Z` を付けて返します |
| `container` | `Edm.Binary` | オブジェクトフィールド。rows では `{"filename": "a.png", "contentType": "image/png", "base64": "..."}` (`contentType` は省略可)。要求の本文では上の Base64 と注釈。主キー・`calculation`・`unique`・`valueList` にはできません |

付いている `mock-data.json` は架空のサンプルです (`database` = `Sales`)。

| 表 | 行 | 主キー | フィールド |
|---|---|---|---|
| `Customers` | 20 | `CustomerID` (テキスト・自動入力なし) | `会社名` (必須)・`Contact Name`・`Prefecture`・`Status` (値一覧 `顧客ステータス`)・`CreditLimit` (数字)・`IsActive` (数字 1/0)・`UpdatedAt` (タイムスタンプ) |
| `Products` | 8 | `ProductCode` (テキスト) | `ProductName` (必須)・`Category` (値一覧 `商品分類`)・`UnitPrice`・`Discontinued` (数字 1/0)・`発売日` (日付)・`カタログ` (オブジェクト。`P-100` だけ小さな PNG) |
| `Orders` | 25 | `OrderID` (数字・シリアル。1001〜1025) | `CustomerID` (必須)・`OrderDate` (日付・必須)・`Amount`・`Note`・`AmountWithTax` (計算 = `round(Amount * 1.1)`)・`Version` (楽観ロック用)・`Deleted` (論理削除用 1/0) |
| `OrderLines` | 30 | `LineID` (テキスト・UUID) | `OrderID` (数字・必須)・`ProductCode`・`Quantity`・`UnitPrice`・`受け取り時刻` (時刻) |
| `Staff` | 6 | `StaffID` (テキスト) | `Email` (一意。1 人は空欄)・`氏名` (必須)・`Role`・`IsActive` (数字 1/0) |
| `AuditLog` | 12 | なし (ROWID) | `EventTime` (タイムスタンプ・必須)・`Action` (必須)・`TableName`・`RecordKey`・`StaffID` |

アカウントは接続用の `mock_user` / `mock-password` (権限セット `[Full Access]`) のほかに、ログインを試すための `taro.yamada@example.com` / `taro-password` (`営業`) と `hanako.sato@example.com` / `hanako-password` (`閲覧のみ`) があります (どれも架空のものです)。
値一覧は `顧客ステータス` (値と表示) と `商品分類` (値だけ)、スクリプトは `CLBIdentity` (identity)・`CountOrders` (受注の件数。引数は顧客コード)・`Echo`・`Ping` (`pong` を返す)・`FailScript` (エラー 3) です。

検索・並び・ページングを試しやすいよう、空欄の値・同じ値の行 (都道府県・状態)・`'` を含む値 (`Customers` の `会社名`)・論理削除済みの行 (`Orders` の `Deleted` = 1) を混ぜてあります。

## 実物と同じとは限らない点

このモックは、**コネクターが前提にしている FileMaker の OData API の振る舞いどおりに応える**ものです。FileMaker Server の実際の応答を写したものではありません。
コネクターの前提そのものが実物と違っていれば、モックでは動いて実物では動きません。実物で使う前に、検証用の FileMaker Server で確かめてください。

- **受け付ける構文**: コネクターが送る形 (と条件つきの PATCH / DELETE) だけを受け付け、それ以外は 400 にしています。FileMaker の OData API は `$expand`・`$batch`・`$apply` のほかの変換などにも応えるとされていますが、モックでは拒否します
- **集計 (`$apply`)**: `$filter` と `$apply` の組み合わせ・`filter(...)` の変換を断ること・行が無いときの応答 (軸なし 1 行・軸あり 0 行)・集計値の型の注釈は実物 26.0.3 で確かめました。
  空欄の軸のグループ・`sum` / `average` の値 (数値か文字か・小数の桁)・文字の軸の大文字小文字のまとめ方は確かめていません (モックは SQLite の `group by` / `sum` / `avg` / `count(distinct)` の結果をそのまま返します)
- **文字の比較と並び**: `eq` / `contains` / 範囲の比較が大文字小文字・全角半角・ひらがなカタカナを区別すること、並びが文字コード順であること、`contains` の `%` `_` `\` の意味は実物 26.0.3 で確かめました。
  FileMaker の比較・並びはフィールドの索引の言語 (照合順序) に従うとされているので、索引の言語を変えたフィールドでは違うことがあります。`contains` の末尾の `\` の意味は確かめていません (モックは文字として扱います)
- **空欄**: 空欄の比較は SQL と同じ意味 (`ne` と `not (f eq ...)` は空欄の行を返さない)、並びで空欄は昇順の最初・降順の最後、書き込みの `""` は空欄として持つ、`$filter` の `''` は 400 (`-1002`) で、どれも実物 26.0.3 で確かめました
- **数字**: 内部では整数か倍精度の浮動小数点数で持つので、桁の多い値・小数の計算は FileMaker と違う値になることがあります。数字のフィールドには JSON の数値しか書けません (FileMaker の数字フィールドは文字も持てますが、OData でそれがどう読み書きされるかは確かめていません)
- **タイムスタンプ**: 時差を捨てて壁時計の値で持ち、`Z` を付けて返します。FileMaker の OData がタイムスタンプをどう返すか (時差の付け方・`fmodata.gmtoffset` などの Prefer) は確かめていません。
  `$filter` のリテラルが `Z` で終わるものと日付だけに限られることは実物 26.0.3 で確かめましたが、日付だけのリテラルとタイムスタンプのフィールドの比べ方は確かめていません
- **応答の形**: 一覧の封筒は `@odata.context` / `@odata.count` / `@odata.nextLink` の長い名前です。公開されている FileMaker の応答には短い `@context` もあり、行には `@id` / `@editLink` が付きます (コネクターはどちらの名前も読み、行の `@` で始まるキーは無視します)。モックは短い名前と行の注釈を返しません。`$metadata` は公開されている形 (型名・名前空間・注釈) に合わせましたが、`FieldID` / `TableID` の値・`ServerVersion` はモックが決めたものです。値一覧・関連 (NavigationProperty)・`Global` / `Summary` / `VersionID` などの注釈は出しません
- **作成の応答**: `Prefer` なしは 201 + 行 + `{表}('キー')` の Location、`return=minimal` は 204 + `preference-applied` + `{表}(ROWID=n)` の Location で、実物 26.0.3 で確かめました。`return=representation` の応答と `OData-EntityId` を返すかは確かめていません
- **無い行への PATCH と DELETE**: `If-Match` なしの PATCH は 201 で新しい行、`If-Match: *` の PATCH と DELETE は 404 と `-1023` で、実物 26.0.3 で確かめました。ほかの版で同じかは確かめていません
- **条件つきの PATCH / DELETE**: ステータスと `fmodata.affected_rows`・0 件でも行を作らないこと・`ETag` を返さず `If-Match` を見ないことは実物 26.0.3 で確かめました。
  実物の PATCH の応答の本文は `{"@context": ..., "value": []}` (変わった行があっても空。モックは本文を返さない。コネクターは読まない)。
  途中の行で失敗したときに前の行が戻るか (モックは戻さない)・FileMaker Pro で編集中の行があるときの動きは確かめていません
- **URL の長さ**: 8,176 バイトを超えると 414 は実物 26.0.3 (Linux) で確かめました。Windows 版・リバースプロキシを挟んだ構成では上限が違うことがあります
- **ROWMODID**: 更新のたびに 1 増やします。FileMaker の修正回数と同じ増え方 (作成時の値など) かは確かめていません。`ETag` / `@odata.etag` は返しません
- **主キー**: `$metadata` の Key はデータのファイルの `key` です。FileMaker が Key に選ぶフィールドの条件 (一意・必須・入力値の制限など) は再現しません。複合キーはありません。自動入力の主キーは送れば上書きでき、主キーの値を PATCH で変えられます (FileMaker では「変更を禁止」の設定しだい)
- **書き込み**: 検証は 型・必須・一意だけです。FileMaker の入力値の制限 (範囲・計算式など)・自動入力 (作成日時・作成者など)・スクリプトトリガは再現しません。計算フィールドに null を送っても 400 です
- **エラー**: 上の表の「実物」に ✓ の付いたものは、実物 26.0.3 で同じステータスと `code` (と `message` の文言) を確かめました。それ以外の `code` の数字と `message` の文言はモックが選んだものです (FileMaker のエラーコードの番号を借りていますが、FileMaker が同じ場面で同じ番号を返すかは確かめていません)
- **ページング**: `@odata.nextLink` は `$skip` を進めた URL です。FileMaker の nextLink の形 (`$skiptoken` など) は確かめていません。コネクターは nextLink をそのままたどるので、形の違いは影響しないはずです
- **認証**: アカウントごとのアクセス権 (表・フィールド・レコードの制限・`fmodata` の拡張アクセス権) はありません。アカウントやパスワードが違えば 401 で、403 は返しません。
  ゲストアカウント・空のパスワードのアカウントはありません。認証は ファイル名・表の有無より先に確かめます。FileMaker Cloud (Claris ID)・OAuth はありません
- **値一覧**: システムの表の名前・列 (`ValueListName`・`FirstValues`・`SecondValues` など)・`EnumType` の注釈の値は、実物で確かめていない前提でモックが決めたものです。
  値一覧の名前に URL で特別な文字があるときの表の指し方・別のフィールドの値を使う値一覧・権限で値一覧が読めないときの応答も確かめていません
- **スクリプト**: 応答の形 (`code` が数値か文字か・`resultParameter` の型)・スクリプトがエラーのときの HTTP のステータスは確かめていません (無いスクリプトの 404 と `-1029` は実物 26.0.3 で確かめました)。
  スクリプトのすること (`action`) はモックの決めごとで、FileMaker のスクリプトを動かすわけではありません
- **オブジェクトフィールド**: 公式資料に沿って作りましたが、実物で確かめていません。`$metadata` の型 (版により `Edm.Binary` / `Edm.Stream`)・既定の応答に入らないこと・`$value` の `Content-Disposition` と空のときの応答 (204 は OData の規格から決めたもの)・
  `null` で空になること・注釈の無いときの名前 (`Untitled.png`) と `Accept: application/octet-stream` の扱い (どちらも第三者の報告)・画像と PDF 以外の種類を受け付けるかは確かめていません。
  バイト列での更新 (`PATCH {表}(キー)/{フィールド}`) には応えません (コネクターは送りません)。外部保存・参照で保存したオブジェクトはありません。`ROWMODID` はオブジェクトを書いたときも 1 増やします
- **呼び出しの制限**: 同時接続数・送信量の制限は再現しません。障害 (5xx・切断・遅延) はテストから仕込んだときだけ起きます
