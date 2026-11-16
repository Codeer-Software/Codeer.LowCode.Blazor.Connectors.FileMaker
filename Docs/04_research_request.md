# 追加調査の依頼 (REQ-01): FileMaker OData API の実際の挙動

依頼日　2026-11-16　／　依頼元　Codeer.LowCode.Blazor.Connectors.FileMaker の実装担当

## 背景

コネクターは、通常のモジュール (一覧・検索・詳細・保存) を **FileMaker OData API** (`/fmi/odata/v4`) で実装している
(理由と作りはリポジトリの `CLAUDE.md` の「設計」)。実物の FileMaker Server にはまだ一度もつないでおらず、
下の項目は公開資料の読みと一般の OData の知識から置いた前提のまま実装してある。前提が違えばコードを直すので、**実際の要求と応答で**確かめたい。

## 回答の形

- 項目ごとに「前提どおり / 違う (実際はこう) / 版による / 確認できず」のどれかを先頭に書く
- 根拠は、公式資料なら URL と該当箇所の引用、実測なら FileMaker Server の版・OS・要求 (URL・ヘッダー・本文) と応答 (ステータス・ヘッダー・本文) をそのまま (ホスト名・アカウントは伏せる)
- 公式資料と実測が食い違うときは両方を書く
- 推測は推測と書く。一般の OData の仕様からの類推は根拠にしない (FileMaker の実装がどうかを知りたい)
- 実測できる環境が無ければ、公式資料・Claris Community・リリースノートで分かった範囲と、実測に必要な環境 (版・設定) を書く

## A. メタデータ (`GET {db}/$metadata`)

コードの前提: EDMX (XML) で、`EntityContainer` の `EntitySet` (名前 = テーブルオカレンス名) が `EntityType` を指し、`EntityType` に `<Key><PropertyRef Name="..."/></Key>` と `<Property Name Type Nullable>` が並ぶ。

1. 実際の `$metadata` の全文の例 (テキスト・数字・日付・時刻・タイムスタンプ・オブジェクト・計算・集計・グローバル・繰り返しの各フィールドと、主キーあり / なしの表を含むもの)
2. フィールドの種類ごとの `Type` (`Edm.String` / `Edm.Decimal` / `Edm.Date` / `Edm.TimeOfDay` / `Edm.DateTimeOffset` / `Edm.Binary` / `Edm.Stream` のどれになるか)
3. 主キーの決まり方。「一意 + 空欄不可」の入力値の制限があるフィールドが `Key` になるという理解で合っているか。該当が複数あるとき・無いときはどうなるか。主キーの無い表の `Key` は `ROWID` と書かれるか、`ROWID` は `Property` にも並ぶか
4. 計算・集計・グローバル・自動入力 (シリアル・UUID・作成日時など) のフィールドを見分ける注釈 (`Annotation Term="..."`) の名前と値。書き込めないフィールドを $metadata だけで判別できるか
5. フィールド名・表名に日本語、空白、記号 (`::`・`.`・`-`・`/`・`"`) を含むとき、`Name` はどう書かれるか (そのまま / エスケープ / 別名)
6. 繰り返しフィールドは $metadata にどう出るか
7. アカウントのアクセス権で見えない表・フィールドは $metadata から消えるか
8. `Nullable="false"` はどのフィールドに付くか (入力値の制限の「空欄不可」と対応するか)

## B. 読み出し (`GET {db}/{table}`)

9. 応答の全体の形の例 (`@odata.context`・`value`・件数・次ページのキー名)。件数は `@odata.count` か `@count` か。次ページは `@odata.nextLink` か `@nextLink` か
10. 値の形: 数字フィールドは JSON の数値か文字列か (桁の多い値・小数・空欄)。日付・時刻・タイムスタンプの文字列の形 (タイムスタンプに `Z` や時差が付くか・どの時刻帯の値か)。空欄は `null` か `""` か、キーごと省かれるか
11. `$select`・`$filter`・`$orderby` で、名前に日本語・空白を含むフィールドの書き方 (`"名前"` で囲むのか・囲まなくてよいのか・URL エンコードだけか)。パスの表名に日本語・空白を含むときの書き方
12. `$filter` で使える演算子と関数の一覧 (`eq ne gt ge lt le and or not`・`contains` / `startswith` / `endswith`・`in`・`null` との比較)。対応していない書き方を送ったときの応答
13. null の比較: `field eq null` / `field ne null` は空欄の行に合うか。`field ne 'A'` は空欄の行を返すか (SQL と同じく返さないのか、OData の仕様どおり返すのか)。`not (field eq 'A')` も同じく、空欄の行を返すか
14. 文字の比較 (`eq`・`contains`) は大文字と小文字・全角と半角・ひらがなとカタカナを区別するか。フィールドの索引の言語設定に左右されるか
15. `$filter` のリテラルの書き方: 文字 (`'...'`・`'` の重ね)、数値、日付 (`2026-11-16`)、時刻、タイムスタンプ (`2026-11-16T10:00:00Z`)。数字フィールドを文字と比べたとき・その逆のときの動き
16. `$count=true` を `$filter`・`$top` と一緒に使えるか (件数は絞り込み後・`$top` の前か)。`GET {db}/{table}/$count?$filter=...` は使えるか。どちらが速いか
17. `$top` / `$skip` を付けないときの 1 回の上限と、`@odata.nextLink` の形 (絶対 URL か・そのまま GET してよいか・認証ヘッダーは同じでよいか)
18. `$orderby` を付けないときの順序。`$skip` でページを送るとき、同じ並びキーの行の順序は安定するか
19. `$select` に主キー・`ROWID`・`ROWMODID` を書けるか。計算・集計フィールドを `$select` / `$filter` / `$orderby` に使えるか (非保存の計算は遅い / 拒否される、など)
20. `or` を 50 個つないだ `$filter` (`id eq 1 or id eq 2 ...`) は通るか。URL の長さの上限。`$batch` や POST での問い合わせに逃がす方法があるか

## C. 書き込み

21. `POST {db}/{table}` の応答: 既定で作った行の全項目が返るか。`Prefer: return=representation` / `return=minimal` の効き方。自動入力の主キー (シリアル・UUID) は応答の本文・`Location` / `OData-EntityId` ヘッダーのどこで分かるか
22. `PATCH {db}/{table}(key)` の応答のステータスと本文。存在しないキーのときの応答
23. キーの書き方: 文字のキー `T('C-100')`・数値のキー `T(100)`・UUID・`ROWID`。キーの値に `'`・`/`・日本語を含むときの書き方
24. **`$filter` つきの `PATCH` / `DELETE` (`PATCH {db}/{table}?$filter=id eq 1 and version eq 3`) は使えるか。** 使えるなら、何行変わったかは応答のどこで分かるか (0 行のときの応答)。「Id と版が一致する行だけを更新する」を 1 回の要求で原子的に出来るかを知りたい
25. `ROWMODID` を条件にした更新は出来るか (`If-Match` / ETag・`$filter=ROWMODID eq n`)。OData で楽観ロックを実現する公式の方法はあるか
26. 空欄にする書き方 (`null` を送る / `""` を送る)。数字・日付フィールドを空欄にできるか
27. 計算・集計フィールド・`ROWID` を本文に含めたときの応答 (無視されるか・エラーか・エラーコード)
28. 入力値の制限 (必須・一意・範囲・計算式による制限) に反したときの応答の形 (`error.code` は FileMaker のエラーコードか・どのフィールドかが分かるか)
29. 自動入力 (シリアル・作成者・修正日時・ルックアップ・計算値の自動入力) は OData の POST / PATCH で働くか。スクリプトトリガは起動しないという理解で合っているか
30. `DELETE {db}/{table}(key)` の応答。関連レコードの連動削除 (リレーションシップの「他のテーブルでレコードが削除された時、このテーブルの関連レコードを削除」) は働くか
31. 他の利用者 (FileMaker Pro のクライアント) が編集中 (ロック中) のレコードへの PATCH / DELETE の応答
32. 書き込みで HTTP 5xx・タイムアウトになったとき、実行されていないと言える応答はあるか (二重登録を避けるため、いまは書き込みの 5xx を全部「結果不明」にしている)

## D. 認証・運用

33. Basic 認証を要求ごとに送る方式の負荷: 要求ごとにセッションが作られるか・同時接続数やライセンスの数え方に影響するか・接続を使い回す方法があるか
34. 認証失敗 (アカウント違い・`fmodata` なし・ファイルが閉じている・ファイル名違い) それぞれの HTTP ステータスと本文
35. 利用量・同時要求の上限 (Server と Cloud)。超えたときの応答 (429 か・`Retry-After` があるか)
36. OData が使える FileMaker Server の最小の版と OS (Windows / macOS / Linux)。FileMaker Cloud との違い。`$apply`・Webhook・`$filter` つきの書き込みが使える最小の版
37. エラー応答の本文の形 (`{"error":{"code":"...","message":"..."}}` か)。`code` は FileMaker のエラーコードか

## E. 次の段階の機能を決めるための調査 (実装はまだ)

38. 集計 `$apply=groupby((a,b),aggregate(x with sum as s))` の応答の形・`$filter` / `$orderby` / `$top` との組み合わせ・件数だけの集計 (`aggregate($count as n)`)。日付を月・年に丸めて集計する方法 (計算フィールドを用意するしかないか)
39. 関連の展開 `$expand` は、リレーションシップグラフのどの関係に使えるか。`$expand` 先の列での `$filter` / `$orderby` は出来るか (リンク先の表示名での検索・並びに使いたい)
40. オブジェクトフィールド: 読み (`{table}(key)/{field}/$value`) の応答のヘッダー (ファイル名・Content-Type)、書き (バイナリの PATCH・Base64) の制限 (サイズ・外部保存)
41. 値一覧: `FileMaker_ValueLists` / `FileMaker_ValueList_<名前>` の応答の形。フィールドと値一覧の対応は OData で分かるか (レイアウトにしか無いか)。関連値一覧 (他のフィールドの値で候補が変わる) は取れるか
42. スクリプト `POST {db}/Script.{name}` の要求と応答の形・実行されるアカウントの権限・タイムアウト
43. **FileMaker のアカウントでアプリ (CLB) にログインさせたい。** 利用者が入力したアカウント名とパスワードを、サーバー側から FileMaker に 1 回送って正しいかを確かめる軽い要求はどれか
    (OData の `GET {db}`・Data API の `POST sessions` → `DELETE sessions`)。確かめたアカウントの名前・アクセス権セット名を取る方法 (`Get(アカウント名)` を返すスクリプト以外にあるか)。
    外部認証 (Entra ID / OAuth) のアカウントのときはどうなるか
44. Data API と OData を同じファイルで併用するときの注意 (ライセンス・設定・主キーと recordId / `ROWID` の対応)。OData の `ROWID` は Data API の `recordId` と同じ値か
45. FileMaker Cloud (Claris ID) で OData を使うときの認証の手順 (`Authorization: FMID {token}`)・トークンの取り方と期限・サーバー間連携 (人のログインなし) で使えるか

## 優先順

実装済みの読み書きに直結する A (1〜5)・B (9〜17)・C (21〜24・26〜28) を先に。次に D、最後に E。
