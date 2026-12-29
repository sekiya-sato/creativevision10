using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvBase;
using CvWpfclient.Helpers;
using System.Globalization;

namespace CvWpfclient.ViewModels._08Zaiko;

/// <summary>
/// 商品別受払表。年月別在庫集計(SummaryStock)を商品（または SKU）単位に合計し、
/// 前月残・入庫・出庫・調整・当月残を年月順に印字する。倉庫別受払表の商品軸版。
///
/// 前月残は前月行の CumulativeSu（累計在庫）を引く。
/// SummaryStock は在庫累計更新（月次更新処理・Phase 15）が作るので、
/// 更新していない年月は行が無く空になる。
/// </summary>
public partial class ShohinInOutReportViewModel : Helpers.BaseReportViewModel {
	protected override string ReportTitle => "商品別受払表";
	protected override string FormFileName => "ShohinInOutReport.qfm";

	[ObservableProperty]
	public partial string StartYearMonth { get; set; } = DateTime.Today.AddMonths(-5).ToString("yyyy/MM", CultureInfo.InvariantCulture);

	/// <summary>出力月数（1〜24）</summary>
	[ObservableProperty]
	public partial string MonthCountText { get; set; } = "6";

	[ObservableProperty]
	public partial string ShohinCodeFrom { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string ShohinCodeTo { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string SokoCodeFrom { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string SokoCodeTo { get; set; } = string.Empty;

	/// <summary>集計単位。true=SKU別（色サイズ別） / false=商品計。</summary>
	[ObservableProperty]
	public partial bool IsBySku { get; set; }

	/// <summary>出力対象。true=動きまたは残高があるもののみ / false=全て。</summary>
	[ObservableProperty]
	public partial bool IsActiveOnly { get; set; } = true;

	[RelayCommand]
	void SelectShohinCodeFrom() => ShohinCodeFrom = SelectShohinCode() ?? ShohinCodeFrom;

	[RelayCommand]
	void SelectShohinCodeTo() => ShohinCodeTo = SelectShohinCode() ?? ShohinCodeTo;

	[RelayCommand]
	void SelectSokoCodeFrom() => SokoCodeFrom = SelectSokoCode() ?? SokoCodeFrom;

	[RelayCommand]
	void SelectSokoCodeTo() => SokoCodeTo = SelectSokoCode() ?? SokoCodeTo;

	string? SelectSokoCode() =>
		ShowSelectDialog<MasterTokui>(typeof(MasterTokui), "TenType=0", "Code")?.Code;

	protected override Task<QueryListSqlParam?> BuildPrintSqlParamAsync(CancellationToken ct) {
		if (!TryParseYearMonth(StartYearMonth, out var start)) {
			return Task.FromResult<QueryListSqlParam?>(null);
		}
		if (!int.TryParse(MonthCountText.Trim(), out var months) || months < 1 || months > 24) {
			MessageEx.ShowWarningDialog("出力月数は 1〜24 で入力してください。", owner: ActiveWindow);
			return Task.FromResult<QueryListSqlParam?>(null);
		}
		ct.ThrowIfCancellationRequested();

		List<string> parameters = [];
		var shohinWhere = "1=1" + BuildCodeRangeWhere(parameters, StockSql.ShohinCode(), ShohinCodeFrom, ShohinCodeTo);
		var sokoWhere = BuildCodeRangeWhere(parameters, StockSql.SokoCode(), SokoCodeFrom, SokoCodeTo);
		var sokoJoin = sokoWhere.Length > 0 ? StockSql.JoinSoko() : "";

		var startDate = start.ToString("yyyy-MM-01", CultureInfo.InvariantCulture);
		var lastOffset = months - 1;
		var colCode = IsBySku ? StockSql.ColCode() : "''";
		var colName = IsBySku ? StockSql.ColName() : "''";
		var sizName = IsBySku ? StockSql.SizName() : "''";
		var activeOnly = IsActiveOnly
			? "WHERE inQty != 0 OR outQty != 0 OR adjustQty != 0 OR cumulativeSu != 0 OR prevSu != 0"
			: "";

		// 在庫集計は数百万行あり、CTE を複数回参照すると MariaDB はそのたびに集計し直す。
		// そのため集計は1回だけにし、先にIdと月でまとめてから名称を付ける。
		var monthFrom = start.AddMonths(-1).ToString("yyyyMM", CultureInfo.InvariantCulture); // 前月残に使う月から
		var monthTo = start.AddMonths(lastOffset).ToString("yyyyMM", CultureInfo.InvariantCulture);
		var monthRange = $"s.SumMonth BETWEEN '{monthFrom}' AND '{monthTo}'";
		// 動きのない商品も出すときは、期間外にだけ在庫がある商品も行に残すため、期間外の月を空の月へまとめる
		var ymExpr = IsActiveOnly ? "s.SumMonth" : $"CASE WHEN {monthRange} THEN s.SumMonth ELSE '' END";
		var stockWhere = (IsActiveOnly ? monthRange : "1=1") + sokoWhere;
		var skuIds = IsBySku ? ", s.Id_Col, s.Id_Siz" : "";
		var skuJoin = IsBySku ? StockSql.JoinSku() : "    LEFT JOIN MasterShohin sh ON sh.Id = s.Id_Shohin";

		var sql = $@"
WITH RECURSIVE seq(n) AS (
    SELECT 0 UNION ALL SELECT n+1 FROM seq WHERE n < {lastOffset}
),
periods AS (
    SELECT
        strftime('%Y%m', date('{startDate}', '+' || n || ' months')) AS ym,
        strftime('%Y%m', date('{startDate}', '+' || n || ' months', '-1 month')) AS prevYm,
        n AS ord
    FROM seq
),
stock AS (
    SELECT
        s.Id_Shohin{skuIds},
        {ymExpr}                AS ym,
        SUM(s.InQty)            AS inQty,
        SUM(s.OutQty)           AS outQty,
        SUM(s.AdjustQty)        AS adjustQty,
        SUM(s.CumulativeSu)     AS cumulativeSu
    FROM SummaryStock s
{sokoJoin}
    WHERE {stockWhere}
    GROUP BY s.Id_Shohin{skuIds}, {ymExpr}
),
grid AS (
    SELECT
        {StockSql.ShohinCode()} AS shohinCode,
        {StockSql.ShohinName()} AS shohinName,
        {colCode}               AS colCode,
        {colName}               AS colName,
        {sizName}               AS sizName,
        p.ord, p.ym,
        SUM(CASE WHEN s.ym = p.ym THEN s.inQty ELSE 0 END)            AS inQty,
        SUM(CASE WHEN s.ym = p.ym THEN s.outQty ELSE 0 END)           AS outQty,
        SUM(CASE WHEN s.ym = p.ym THEN s.adjustQty ELSE 0 END)        AS adjustQty,
        SUM(CASE WHEN s.ym = p.ym THEN s.cumulativeSu ELSE 0 END)     AS cumulativeSu,
        SUM(CASE WHEN s.ym = p.prevYm THEN s.cumulativeSu ELSE 0 END) AS prevSu
    FROM stock s
    CROSS JOIN periods p
{skuJoin}
    WHERE {shohinWhere}
    GROUP BY shohinCode, shohinName, colCode, colName, sizName, p.ord, p.ym
)
SELECT
    substr(ym,1,4) || '/' || substr(ym,5,2) AS ymLabel,
    shohinCode, shohinName,
    colName, sizName,
    prevSu,
    inQty, outQty, adjustQty,
    cumulativeSu
FROM grid
{activeOnly}
ORDER BY shohinCode, colCode, sizName, ord";

		return Task.FromResult<QueryListSqlParam?>(new QueryListSqlParam(typeof(object), sql, [.. parameters]));
	}
}
