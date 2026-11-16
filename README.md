# Codeer.LowCode.Blazor.Connectors.FileMaker

[Codeer.LowCode.Blazor](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual) のモジュールを、Claris FileMaker (FileMaker Server がホストするファイル) の表に結び付けるコネクターです。

FileMaker をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順で FileMaker の表からモジュールを作れます。
一覧・検索・詳細・保存といったいつもの操作が、そのまま FileMaker の読み書きになります。

- 一覧・検索・作成・更新・削除は FileMaker の OData API
- 認証は FileMaker のアカウント (OData の拡張アクセス権を持つもの) の Basic 認証
- FileMaker 側へのスクリプトの配備や、ODBC などの外部の接続ドライバーは不要

> この版は実物の FileMaker Server での動作確認がまだ済んでいません。検証用の FileMaker Server で動作を確かめてから使ってください。

## 使い方

アプリ (サーバー) に `Codeer.LowCode.Blazor.Connectors.FileMaker.Server`、デザイナに `Codeer.LowCode.Blazor.Connectors.FileMaker.Designer` を追加します。

データソースに FileMaker の接続を書き、

```json
{
  "Name": "FileMaker",
  "DataSourceType": "PostgreSQL",
  "ConnectionString": "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=clb_api;Password=..."
}
```

アプリとデザイナの `IDbAccessor` を包みます。

```csharp
//アプリ (サーバー)
var fileMaker = new FileMakerDbAccessor(new DbAccessor(dataSources), FileMakerConnection.FromDataSources(dataSources));

//デザイナ (表の定義は、Tools > FileMaker のメタ情報を更新 で保存したファイルから読む)
var fileMaker = FileMakerDesignerInitializer.CreateDbAccessor(new DbAccessor(dataSources), dataSources);
```

設定の項目・モジュールの作り方・動きと制限は [Docs/FileMaker.md](Docs/FileMaker.md) にあります。

FileMaker Server が無くても、手元で動くモック (`dotnet run --project Source/FileMaker.Mock`) にアプリとデザイナをつないで試せます。使い方と、実物と違う点は [Docs/FileMakerMock.md](Docs/FileMakerMock.md) にあります。

コネクターを組み込んだ Web アプリとデザインのサンプルが `Source/Example` にあります。モックにつないで動かす手順は [Docs/Example.md](Docs/Example.md) にあります。

## ライセンス

MIT
