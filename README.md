# Codeer.LowCode.Blazor.Connectors.FileMaker

[Elaphos](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual) (NuGet: `Codeer.LowCode.Blazor`) のモジュールを、Claris FileMaker (FileMaker Server がホストするファイル) の表に結び付けるコネクターです。

FileMaker をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順で FileMaker の表からモジュールを作れます。
一覧・検索・詳細・保存といったいつもの操作が、そのまま FileMaker の読み書きになります。

- 一覧・検索・作成・更新・削除は FileMaker の OData API
- 認証は FileMaker のアカウント (OData の拡張アクセス権を持つもの) の Basic 認証
- オブジェクトフィールド (ファイル・画像) は専用のフィールドで、ダウンロード・差し替え・削除
- FileMaker 側へのスクリプトの配備や、ODBC などの外部の接続ドライバーは不要

> この版は実物の FileMaker Server での動作確認がまだ済んでいません。検証用の FileMaker Server で動作を確かめてから使ってください。

## 使い方

アプリ (サーバー) に `Codeer.LowCode.Blazor.Connectors.FileMaker.Server`、デザイナに `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` を追加します。

データソースに FileMaker の接続を書き、

```json
{
  "Name": "FileMaker",
  "DataSourceType": "Connector",
  "ConnectionString": "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=clb_api;Password=..."
}
```

アプリとデザイナの `DbAccessor` に、FileMaker のコネクター (`FileMakerConnector`) を渡します (`Connectors`)。

```csharp
//アプリ (サーバー。表の定義は、配られたデザインに入ったメタ情報のファイルから読む)
var metadataFile = FileMakerMetadataFile.FromDeployedDesign(designFileDirectory);
var db = new DbAccessor(dataSources)
{
    Connectors = FileMakerConnection.FromDataSources(dataSources).Select(e => new FileMakerConnector(e, metadataFile)).ToArray(),
};

//デザイナ (表の定義は、Tools > FileMaker のメタ情報を更新 でプロジェクトに保存したファイルから読む)
var db = new DbAccessor(dataSources) { Connectors = FileMakerDesignerInitializer.CreateConnectors(dataSources) };
```

メタ情報のファイルはデザインのプロジェクトのサーバー専用ファイル (ServerFiles) に置かれ、デザインと一緒にアプリへ配られます。

オブジェクトフィールドを画面で扱うときは、クライアント (Blazor) に `Codeer.LowCode.Blazor.Connectors.FileMaker` を追加し、起動時に `FileMakerFieldsInitializer.Initialize()` を呼びます
(クライアントとサーバーの両方。デザイナは `.Designer` が呼びます)。ダウンロードの口 (`FileMakerContainerFieldDesign.DownloadUrl`) はアプリに置きます。手順は [Docs/FileMaker.md](Docs/FileMaker.md) の「オブジェクトフィールド」にあります。

設定の項目・モジュールの作り方・動きと制限は [Docs/FileMaker.md](Docs/FileMaker.md) にあります。

FileMaker Server が無くても、手元で動くモック (`dotnet run --project Source/FileMaker.Mock`) にアプリとデザイナをつないで試せます。使い方と、実物と違う点は [Docs/FileMakerMock.md](Docs/FileMakerMock.md) にあります。

コネクターを組み込んだ Web アプリとデザインのサンプルが `Source/Example` にあります。モックにつないで動かす手順は [Docs/Example.md](Docs/Example.md) にあります。

## ライセンス

MIT
