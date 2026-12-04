using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Security.Cryptography;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>
    /// 実物とモックに同じ行 (顧客・商品・受注・明細) を入れ、同じ操作の結果を突き合わせるための組。
    /// 期待は「モック (= いまのコネクターの想定) で同じ操作をした結果」。モックは既定の行を消してから入れる。
    /// キーは実行ごとに一意 (顧客・商品・明細は接頭辞、受注は 7000 万台の乱数から連番)。
    /// </summary>
    internal sealed class LiveDataset : IAsyncDisposable
    {
        public LiveSchema Live { get; private init; } = null!;
        public MockHarness Mock { get; private init; } = null!;
        public List<string> Customers { get; } = new();
        public List<string> Products { get; } = new();
        public List<decimal> Orders { get; } = new();
        public List<string> Lines { get; } = new();
        /// <summary>受注の顧客に使う、顧客の表に無いコード (結合先が無い行)。</summary>
        public string MissingCustomer { get; private set; } = string.Empty;

        static readonly string[] Tables = { "OrderLines", "Orders", "Products", "Customers", "Staff", "AuditLog" };

        public static async Task<LiveDataset> StartAsync(Action<Codeer.LowCode.Blazor.Connectors.FileMaker.Server.FileMakerConnectionSettings>? edit = null, Action<Codeer.LowCode.Blazor.DesignLogic.DesignData>? editDesign = null)
        {
            var live = LiveSchema.Start(edit, editDesign);
            var mock = await MockHarness.StartAsync(edit: edit, editDesign: editDesign);
            foreach (var table in Tables) mock.Mock.ClearRows(table);
            var set = new LiveDataset { Live = live, Mock = mock };
            try
            {
                await set.SeedAsync();
            }
            catch
            {
                await set.DisposeAsync();
                throw;
            }
            return set;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Live.DisposeAsync();
            }
            finally
            {
                await Mock.DisposeAsync();
            }
        }

        /// <summary>実物とモックの両方に入れる。</summary>
        public async Task AddAsync(string table, string keyLiteral, Dictionary<string, object?> values)
        {
            await Live.SeedAsync(table, keyLiteral, values);
            Mock.Mock.AddRow(table, values);
        }

        async Task SeedAsync()
        {
            var run = Live.Run;
            MissingCustomer = $"CLBX{run}-none";
            //顧客: 数字 (負の小数・15 桁の整数・小数 6 桁・0・空。整数でない値は有効数字 6 桁まで = 実物は JSON の数値の本文をそれ以上の桁で保存しない)・真偽 (1 / 0 / 空)・タイムスタンプ (同じ日の別の時刻・空)・同じ会社名 (C1 と C5)
            var customers = new (string Company, string? Prefecture, string? Status, decimal? Credit, decimal? Active, DateTime? Updated)[]
            {
                ($"実機{run} アルファ", "東京都", "Active", -12.345m, 1, new DateTime(2026, 1, 15, 9, 30, 0)),
                ($"実機{run} ベータ", "大阪府", "Prospect", 123456789012345m, 0, new DateTime(2026, 1, 15, 18, 0, 0)),
                ($"実機{run} ガンマ", null, "Suspended", 0.123456m, null, new DateTime(2025, 12, 31, 23, 59, 59)),
                ($"実機{run} デルタ", "東京都", null, 0m, 1, null),
                ($"実機{run} アルファ", "愛知県", "Active", null, 0, new DateTime(2026, 3, 1, 0, 0, 0)),
                ($"実機{run} イプシロン", "東京都", "Active", 50000.5m, 1, new DateTime(2026, 12, 31, 12, 0, 0)),
            };
            for (var i = 0; i < customers.Length; i++)
            {
                var c = customers[i];
                var id = $"CLBX{run}-C{i + 1}";
                Customers.Add(id);
                await AddAsync("Customers", LiveSchema.Text(id), new()
                {
                    ["CustomerID"] = id, ["会社名"] = c.Company, ["Prefecture"] = c.Prefecture, ["Status"] = c.Status,
                    ["CreditLimit"] = c.Credit, ["IsActive"] = c.Active, ["UpdatedAt"] = c.Updated,
                });
            }

            var products = new (string Name, string? Category, decimal? Price, DateOnly? Release)[]
            {
                ("万年筆", "筆記具", 12000m, new DateOnly(2026, 1, 1)),
                ("コピー用紙", "紙", 450.5m, null),
                ("ファイル", "ファイル", null, new DateOnly(2025, 12, 31)),
            };
            for (var i = 0; i < products.Length; i++)
            {
                var p = products[i];
                var id = $"CLBX{run}-P{i + 1}";
                Products.Add(id);
                await AddAsync("Products", LiveSchema.Text(id), new() { ["ProductCode"] = id, ["ProductName"] = p.Name, ["Category"] = p.Category, ["UnitPrice"] = p.Price, ["発売日"] = p.Release });
            }

            //受注: 年・月をまたぐ日付・空の金額・負の金額・空の備考・顧客の表に無い顧客
            var baseId = RandomNumberGenerator.GetInt32(70000000, 79000000) / 100 * 100;
            var orders = new (int Customer, DateOnly Date, decimal? Amount, string? Note)[]
            {
                (0, new DateOnly(2025, 12, 31), 1000m, "至急"),
                (0, new DateOnly(2026, 1, 1), 2500.75m, null),
                (1, new DateOnly(2026, 1, 15), null, "至急"),
                (1, new DateOnly(2026, 2, 1), -300m, "返品"),
                (2, new DateOnly(2026, 3, 31), 9999.99m, null),
                (4, new DateOnly(2026, 4, 1), 1500m, "通常"),
                (4, new DateOnly(2026, 12, 31), 1500m, "通常"),
                (-1, new DateOnly(2026, 12, 31), 10m, "顧客なし"),
            };
            for (var i = 0; i < orders.Length; i++)
            {
                var o = orders[i];
                var id = (decimal)(baseId + i + 1);
                Orders.Add(id);
                var customer = o.Customer < 0 ? MissingCustomer : Customers[o.Customer];
                await AddAsync("Orders", id.ToString(CultureInfo.InvariantCulture), new()
                {
                    ["OrderID"] = id, ["CustomerID"] = customer, ["OrderDate"] = o.Date, ["Amount"] = o.Amount, ["Note"] = o.Note, ["Version"] = 1m, ["Deleted"] = 0m,
                });
            }

            //明細: 受注 0 は 3 行・受注 4 / 5 は明細なし・時刻の空・商品の空
            var lines = new (int Order, int Product, decimal? Quantity, decimal? Price, TimeOnly? Received)[]
            {
                (0, 0, 2, 12000m, new TimeOnly(9, 0, 0)),
                (0, 1, 10, 450.5m, new TimeOnly(12, 30, 15)),
                (0, 2, 1, null, null),
                (1, 0, 5, 11000m, new TimeOnly(23, 59, 59)),
                (2, 1, 20, 400m, new TimeOnly(0, 0, 0)),
                (3, -1, 1, 300m, new TimeOnly(12, 30, 15)),
                (6, 2, 3, 100m, new TimeOnly(17, 45, 0)),
                (7, 0, 100, 1m, null),
            };
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                var id = $"CLBX{run}-L{i + 1}";
                Lines.Add(id);
                await AddAsync("OrderLines", LiveSchema.Text(id), new()
                {
                    ["LineID"] = id, ["OrderID"] = Orders[l.Order], ["ProductCode"] = l.Product < 0 ? null : Products[l.Product],
                    ["Quantity"] = l.Quantity, ["UnitPrice"] = l.Price, ["受け取り時刻"] = l.Received,
                });
            }
        }

        // ---------------------------------------------------------------- 自分の行に絞る条件

        static FieldValueMatchCondition Match(string variable, MatchComparison comparison, object value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = MultiTypeValue.Create(value) };

        public MatchConditionBase OwnCustomers => Match("Id.Value", MatchComparison.In, Customers.ToList());
        public MatchConditionBase OwnProducts => Match("Id.Value", MatchComparison.In, Products.ToList());
        public MatchConditionBase OwnOrders => Match("Id.Value", MatchComparison.In, Orders.Select(e => e.ToString(CultureInfo.InvariantCulture)).ToList());
        public MatchConditionBase OwnLines => Match("Id.Value", MatchComparison.In, Lines.ToList());

        public MatchConditionBase Own(string module) => module switch
        {
            "Customer" => OwnCustomers,
            "Product" => OwnProducts,
            "Order" or "OrderLocked" or "OrderSoft" or "OrderCalc" => OwnOrders,
            "OrderLine" => OwnLines,
            _ => throw new ArgumentException(module),
        };

        /// <summary>自分の行に絞った条件 (and)。</summary>
        public MatchConditionBase And(string module, params MatchConditionBase[] conditions)
            => MultiMatchCondition.And(new[] { Own(module) }.Concat(conditions).ToArray());
    }
}
