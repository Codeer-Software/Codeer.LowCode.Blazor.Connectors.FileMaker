//明細を 顧客 (受注の先の顧客) × 商品の分類 でまとめ、数量の合計の多い 5 社を出す。
//2 つ目の軸を列にする (Show の第 2 引数 = 行にする軸の数)
void DetailLayoutDesign_OnAfterInitialization()
{
    var agg = new ModuleAggregator<OrderLine>();
    agg.GroupBy(e => e.Order.Customer);
    agg.GroupBy(e => e.Product.Category);
    var quantity = agg.Sum(e => e.Quantity);
    agg.OrderByMeasureDescending(quantity);
    agg.Limit(5);
    Sales.Show(agg, 1);
}
