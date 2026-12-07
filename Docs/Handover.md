# 引き継ぎ

Codeer.LowCode.Blazor.Connectors.FileMaker の作業を引き継ぐ人が、最初に読む文書です (2026-12-07 時点)。

## これは何か

Codeer.LowCode.Blazor (CLB) のモジュールを、Claris FileMaker (FileMaker Server がホストするファイル) の表に結び付けるコネクターです。
FileMaker をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順で FileMaker の表からモジュールを作れます。

| パッケージ | 入れる所 | 内容 |
|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.FileMaker.Server` | アプリ (サーバー) | コネクター本体 (`FileMakerConnector`)。読み出し・集計・書き込み・スクリプトの実行・FileMaker のアカウントの確認 |
| `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` | デザイナ | メニュー「Tools > FileMaker のメタ情報を更新」・デザインチェック・AI 用の仕様 (SpecDocs) |
| `Codeer.LowCode.Blazor.Connectors.FileMaker` | クライアント (Blazor) | オブジェクトフィールド (ファイル・画像) を扱う専用のフィールド |

FileMaker Server の OData API を、FileMaker のアカウントの Basic 認証で呼びます。
作りは先行のコネクター (NetSuite 版) と同じ構成で、Pleasanter 版とも同じ形にそろえてあります。

## いまの状態

**nuget.org に公開済みです。実物の FileMaker Server (26.0.3 評価版) を相手にしたテストも一通り流してあります。**

| 項目 | 状態 |
|---|---|
| 公開済みの版 | `.Server` 0.1.1・`.Designer` 0.1.1・無印 0.1.0 (2026-12-05 公開。参照する本体 `Codeer.LowCode.Blazor` は 1.3.76)。Git のタグは付けていません |
| 通常のテスト (`.Test`) | 957 件成功 (2026-12-05・0.1.1 の記録)。相手は HTTP の偽物とモック (`FileMaker.Mock`) |
| 実物を相手にしたテスト (`Live*Test`) | 242 件成功 (同上)。`[Explicit]` なので、指定したときだけ動きます |
| デザイナの GUI テスト (`.DesignerTest`) | モック相手 8 件成功 (同上)。実物相手 1 件は 2026-12-05 に成功 |
| サンプルアプリ (`Source/Example`) | モック相手と実物相手の両方で、ブラウザで操作して確認済み (実物相手は手動。テストにはしていません) |

実物で確かめたのは、FileMaker Server 26.0.3 評価版 (WSL 2 の Ubuntu で動かしたもの・`https://localhost`・既定の自己署名の証明書) だけです。
Windows 版の FileMaker Server・ほかの版・FileMaker Cloud・リバースプロキシを挟んだ構成・ファイルを閉じた状態は確かめていません。確認済みの範囲の一覧は [TODO.md](TODO.md) の 1 にあります。

## 準備

- Visual Studio 2022 (.NET デスクトップ開発。`.Designer`・`.DesignerTest`・サンプルのデザイナが WPF のため)
- .NET 8 SDK と .NET 10 SDK (サンプルの Web アプリが .NET 10)
- 参照するパッケージは nuget.org から取ります (リポジトリに `NuGet.config` はありません)。clone してすぐビルドできます
- デザイナの GUI テストとサンプルのデザイナは、CLB のライセンスを登録したマシンで動かします

### 手元に置くリポジトリ

| リポジトリ | 要るとき |
|---|---|
| このリポジトリ | いつも。ビルドとテストはこれだけでできます (ほかのリポジトリのコードは参照していません) |
| NetSuite 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite | 作りの手本 (プロジェクトの分け方・csproj・テストのハーネス・Example・デザイナの結線・GUI テスト) |
| Pleasanter 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Pleasanter | 兄弟のコネクター。接続の失敗の扱いなど、同じ不具合をそろえて直すとき |
| マニュアル https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual | 本体がコネクターに渡すものの約束が [データソースのコネクターを作る](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) にあります (Web で読めます) |
| CLB の本体 `Codeer.LowCode.Blazor` (社内のリポジトリ。公開していません) | 無くても作業できます。マニュアルに書いていない細かい所を確かめたいときだけ (本体のソースのコメントが正本です) |
| Starter https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter | サンプルの Web アプリを作り直すとき (`Source/Example` は Starter の Cookie のホストを元にしたもの) |

### ビルドとテスト

Visual Studio なら `Source/Codeer.LowCode.Blazor.Connectors.FileMaker.slnx` を開いて、ビルドとテスト エクスプローラーでの実行ができます。

コマンドなら次のとおりです。

```bash
cd Source
dotnet build Codeer.LowCode.Blazor.Connectors.FileMaker.Server -m:1
dotnet test Codeer.LowCode.Blazor.Connectors.FileMaker.Test -m:1
```

通常のテストは FileMaker Server が無くても動きます (偽物とモックが相手。`Live*Test` は指定しなければ動きません)。
`.Designer`・`.DesignerTest`・`Example/LowCodeApp.Designer` は WPF なので dotnet CLI ではビルドせず、Visual Studio か、その MSBuild を使います。GUI テストの動かし方は [CLAUDE.md](../CLAUDE.md) の「GUI テスト (DesignerTest)」にあります。

### 実物を相手にしたテストの接続情報

接続先とパスワードは環境変数で渡します (プロセスかユーザーの環境変数)。値をコード・設定のファイル・文書に書きません。

| 環境変数 | 内容 |
|---|---|
| `CLB_FILEMAKER_TEST_PASSWORD` | 連携用のアカウントのパスワード (必須。無ければ実物のテストは飛ばされます) |
| `CLB_FILEMAKER_TEST_HOST` / `_DATABASE` / `_TABLE` / `_USER` / `_FIELD` | 接続先 (既定は `https://localhost`・`CLBFileMakerTest`・`clb_test`・`Name`) |
| `CLB_FILEMAKER_TEST_THUMBPRINT` | 自己署名の証明書の拇印 (その証明書だけを信頼します) |
| `CLB_FILEMAKER_TEST_SALES_PASSWORD` ほか (`_READONLY_`・`_NODATA_`・`_NOVALUELIST_`・`_NOSCRIPT_`・`_PARTIAL_`・`_MIXEDCASE_`・`_INACTIVE_`) | 権限の違うアカウントのパスワード (無ければそのテストは飛ばされます) |

くわしくは `Source/Codeer.LowCode.Blazor.Connectors.FileMaker.Test/Harness/LiveHarness.cs` と、各 `Live*Test` の冒頭のコメントにあります。

## 読む順

1. この文書
2. [README.md](../README.md) と [FileMaker.md](FileMaker.md)・[FileMakerMock.md](FileMakerMock.md)・[Example.md](Example.md) — 利用者から見た使い方と制限、モック、サンプル
3. [CLAUDE.md](../CLAUDE.md) — 設計の全部 (なぜそうしたか・実物で確かめたこと・決めてあること)。Claude Code 用ですが、人が読む設計書でもあります
4. [TODO.md](TODO.md) — 確認済みの範囲と、残っている作業
5. [05_filemaker_odata_research_results.md](05_filemaker_odata_research_results.md) — OData API の挙動の調査の回答 (質問は [04_research_request.md](04_research_request.md))。公開資料による回答で、実機の測定はありません

`01`〜`03` は作り始める前の外部の調査資料です。提案であって決定ではありません (食い違う所は CLAUDE.md が正)。

## 知っておくこと

### 土台は Data API ではなく OData API

調査資料は Data API (レイアウト単位) を勧めていますが、本体が渡す条件・並び・ページ・件数がほぼそのまま写ること、表の主キーをモジュールの Id に使えることから、OData API にしました。
理由の全部は CLAUDE.md の「なぜ Data API ではなく OData API か」にあります。

### 実物の検証用のファイルはリポジトリに無い

実物のテストが相手にしていた FileMaker のファイル (`CLBFileMakerTest`。モックと同じ表・値一覧・スクリプト・権限の違うアカウントを設定したもの) と、それを動かしていた FileMaker Server は、前任者の手元の検証環境にあり、リポジトリには入っていません。作り方の手順書もリポジトリにはありません。
実物で確かめ直すときは、FileMaker Server の評価版 (45 日) を用意し、ファイルを作り直します。手がかりは次のとおりです。

- 表・値一覧・スクリプトの形: `Source/FileMaker.Mock/mock-data.json` と [FileMakerMock.md](FileMakerMock.md)
- テストが前提にしている表・アカウント: `Harness/LiveSchemaHarness.cs` と各 `Live*Test` の冒頭のコメント (表 `Attachments` / `Validations` / `StatusMaster`、ゲストを有効にした別のファイルなども使います)
- 評価版の入手と試験の準備: [05_filemaker_odata_research_results.md](05_filemaker_odata_research_results.md) の「付録1」

### 実物を相手にするときの注意

- 誤ったパスワードを続けて送ると、連携用のアカウントが約 5 分ロックされます。そのため「誤ったパスワード」のテストはまとめて流していません
- `LiveFileMakerTest` は元の表に行を残すので、普段は流しません
- テストを流している間は、同じファイルを FileMaker Pro で操作しません
- FileMaker Server を WSL 2 で動かす場合、WSL は使っていないと止まり、FileMaker Server も一緒に止まります (前任者は WSL のプロセスを 1 つ動かし続けて防いでいました)
- テストが終わったら、作った行が残っていないことを `$count` で確かめます

### サンプルのメタ情報はモックの定義

`Source/Example/Design/ServerFiles/filemaker.FileMaker.metadata.json` はモックから作ったものです。実物につなぐときは、デザインのプロジェクトをリポジトリの外に写し、写しの方でメタ情報を更新します (リポジトリのファイルは書き換えません。手順は [Example.md](Example.md) の「実物の FileMaker Server につなぐ」)。

### 兄弟のコネクターとは写しで持っている

NetSuite 版・Pleasanter 版とは同じ作りで、結合・集計をメモリで行う部品などは各リポジトリが写しで持っています (共通化は先送りと決めてあります)。
0.1.1 は 3 本を横に並べて見直し、同じ修正をそろえて入れた版です。一方で不具合を直したら、ほかの 2 本にも同じ不具合が無いかを確かめます。

## 次にやること

急ぎのものはありません。くわしくは [TODO.md](TODO.md)。

1. **まだ実物で確かめていない環境**: Windows 版の FileMaker Server・26.0.3 以外の版 (条件つきの更新の件数のヘッダーを返すか)・リバースプロキシ・FileMaker Cloud・ファイルを閉じた状態
2. **オブジェクトフィールドの細部**: 参照で保存したオブジェクト・Office などほかの種類
3. **本体のパッケージを上げるとき**: 本体の `ModuleDataIO` を通すテスト (`Mock*Test`) で確かめます
4. 未実装 (ポータル・繰り返しフィールド・利用者本人の権限での接続・FileMaker Cloud) は、要望が来てから

## 守ること

- **公開リポジトリです。** FileMaker Server のホスト名・アカウント・パスワード・証明書の拇印の実物を、コード・テスト・文書・コミットに入れません (例は `fms.example.com` と架空の値)。
  実物の接続情報は環境変数に置きます。デザイナの `designer.settings.Development.json` は Git に入らない設定です
- 実物で確かめていないことを「確認済み」と書かない
- 公開済みの版で作り直さない。次に直したら 0.1.2 以降にします (変えたパッケージだけ版を上げる。`PackageReleaseNotes` は英語で短く・毎回書き直す)
- CLB の本体・Starter は、それぞれのリポジトリで変えます (このリポジトリの都合で直接は変えません)
- 文書は日本語。会社名の表記は Codeer

## Claude Code で作業するとき

このリポジトリのフォルダで Claude Code を開けば、[CLAUDE.md](../CLAUDE.md) が自動で読み込まれ、設計・ビルドの手順・守ることが伝わります。準備は要りません。

- 最初の依頼は「`Docs/Handover.md` と `Docs/TODO.md` を読んで、現在地を教えて」で通じます
- 設計を変えた・実物で何かが分かったときは、CLAUDE.md と TODO.md も一緒に直させてください (次に開いたときの前提になります)
- 個人の設定 (`.claude/settings.local.json`・`CLAUDE.local.md`) は Git に入りません。チームで共有したい設定ができたら `.claude/settings.json` に置いてコミットします
