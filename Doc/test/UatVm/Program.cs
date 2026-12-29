using System.IO;
using UatVm;
using UatVm.Scenarios;

// VM駆動UATハーネスの入口。
// シナリオを増やす場合は _scenarios へ1行追加する（ハーネス本体は変更しない）。
//
//   dotnet run --project Doc\test\UatVm\UatVm.csproj -- billing --url http://127.0.0.1:5002
//
var scenarios = new Dictionary<string, Func<VmSession, Task>>(StringComparer.OrdinalIgnoreCase) {
	["billing"] = BillingCalculationScenario.RunAsync,
	["shime20"] = ShimeBoundaryScenario.RunAsync,
	["numbering"] = BillingNumberingScenario.RunAsync,
	["e7"] = PaysakiWarningScenario.RunAsync,
	["closingblock"] = ClosingChangeBlockScenario.RunAsync,
	["taxmix"] = TaxMixScenario.RunAsync,
	["material"] = MaterialPurchaseScenario.RunAsync,
	["uat06payment"] = Uat06PaymentScenario.RunAsync,
	["paymentreports"] = PaymentReportsScenario.RunAsync,
	["urikakereport"] = UrikakeReportScenario.RunAsync,
	["juchushipping"] = JuchuShippingScenario.RunAsync,
	["transfer"] = TransferScenario.RunAsync,
	["intransitclear"] = InTransitClearScenario.RunAsync,
	["stocktake"] = StocktakeScenario.RunAsync,
	["costuat"] = CostUatScenario.RunAsync,
	["cost3m"] = Cost3MonthScenario.RunAsync,
	["cost2022"] = Cost2022TrialScenario.RunAsync,
	["uat01screen"] = Uat01ScreenScenario.RunAsync,
	["uat08opening"] = OpeningBalanceUatScenario.RunAsync,
	["shopdailysales"] = ShopDailySalesQueryScenario.RunAsync,
	["jodaibulkextract"] = JodaiBulkExtractScenario.RunAsync,
	["jodaiscope"] = JodaiScopeScenario.RunAsync,
	["jodaipricematrix"] = JodaiPriceMatrixScenario.RunAsync,
	["jodaiconfirm"] = JodaiConfirmScenario.RunAsync,
	["jodaiconfirmflow"] = JodaiConfirmFlowScenario.RunAsync,
	["cancel"] = CancelDuringRebuildScenario.RunAsync,
	["resummaryall"] = ResummaryAllScenario.RunAsync,
	["invoicepreflight"] = InvoicePreflightScenario.RunAsync,
	["manuallock"] = ManualLockScenario.RunAsync,
	["manuallock2"] = ManualLockCoverageScenario.RunAsync,
	["manuallockrace"] = ManualLockRaceScenario.RunAsync,
	["manuallockrestart1"] = ManualLockRestartScenario.RunAsync,
	["manuallockrestart2"] = ManualLockRestartScenario.RunAsync2,
	["denpyonew"] = DenpyoNewButtonScenario.RunAsync,
	["yosan20260926"] = YosanScreenScenario.RunAsync,
	["hachu20260926"] = HachuScreenScenario.RunAsync,
	["jyuchu20260926"] = JyuchuScreenScenario.RunAsync,
	["shiire20260926"] = ShiireScreenScenario.RunAsync,
	["haibunscreen"] = HaibunScreenScenario.RunAsync,
	["haibunorder"] = SalesOrderAllocationScenario.RunAsync,
	["haibunstock"] = InventoryAllocationScenario.RunAsync,
	["haibunreceipt"] = PurchaseReceiptAllocationScenario.RunAsync,
	["haibunreservation"] = CustomerReservationScenario.RunAsync,
	["haibunflow"] = HaibunFlowScenario.RunAsync,
	["logisticsflow"] = LogisticsFlowScenario.RunAsync,
	["storeflow"] = StoreFlowScenario.RunAsync,
	["hhtprint"] = HhtPrintScenario.RunAsync,
	["nouhinprintfail"] = NouhinPrintFailScenario.RunAsync,
	["totalflow"] = TotalFlowScenario.RunAsync,
	["taxguard"] = TaxGuardScenario.RunAsync,
	["autoreplenish"] = AutoReplenishScenario.RunAsync,
	["haibun-data-mente"] = HaibunDataMenteScenario.RunAsync,
	["pointmaster"] = PointMasterScenario.RunAsync,
	["pointcampaign"] = PointMasterCampaignScenario.RunAsync,
	["pointcampaigntarget"] = PointCampaignTargetScenario.RunAsync,
	["pointcampaigncalc"] = PointCampaignCalcScenario.RunAsync,
	["pointflow"] = PointFlowScenario.RunAsync,
	["pointmigration"] = PointMigrationScreenScenario.RunAsync,
	["customerprofile"] = CustomerProfileScenario.RunAsync,
	["aiquery"] = AiQueryScenario.RunAsync,
	["aiquerydb"] = AiQueryDbScenario.RunAsync,
	["oplog"] = OperationLogScenario.RunAsync,
	["pointsummary"] = PointSummaryLayoutScenario.RunAsync,
	["rfm"] = RfmCrossAnalysisScenario.RunAsync,
	["corporate"] = CorporateAnalysisScenario.RunAsync,
	["menulayout"] = MenuLayoutScenario.RunAsync,
	["menuperm"] = MenuPermissionScenario.RunAsync,
	["loginguard"] = LoginGuardScenario.RunAsync,
	["switchdb"] = SwitchDbScenario.RunAsync,
	["mastercrud"] = MasterCrudScenario.RunAsync,
	["democapture"] = DemoCaptureScenario.RunAsync,
};

// シナリオが網羅データを必要とする場合の投入処理。CvServer起動前に呼ばれる。
var seeders = new Dictionary<string, Action<string>>(StringComparer.OrdinalIgnoreCase) {
	["shime20"] = ShimeBoundaryScenario.Seeder,
	["numbering"] = BillingNumberingScenario.Seeder,
	["e7"] = PaysakiWarningScenario.Seeder,
	["closingblock"] = ClosingChangeBlockScenario.Seeder,
	["taxmix"] = TaxMixScenario.Seeder,
	["material"] = MaterialPurchaseScenario.Seeder,
	["uat06payment"] = Uat06PaymentScenario.Seeder,
	["paymentreports"] = PaymentReportsScenario.Seeder,
	["juchushipping"] = JuchuShippingScenario.Seeder,
	["transfer"] = TransferScenario.Seeder,
	["intransitclear"] = InTransitClearScenario.Seeder,
	["stocktake"] = StocktakeScenario.Seeder,
	["costuat"] = CostUatScenario.Seeder,
	["cost3m"] = Cost3MonthScenario.Seeder,
	["cost2022"] = Cost2022TrialScenario.Seeder,
	["uat01screen"] = Uat01ScreenScenario.Seeder,
	["uat08opening"] = OpeningBalanceUatScenario.Seeder,
	["jyuchu20260926"] = JyuchuScreenScenario.Seeder,
	["haibunscreen"] = HaibunScreenScenario.Seeder,
	["haibunorder"] = SalesOrderAllocationScenario.Seeder,
	["haibunstock"] = InventoryAllocationScenario.Seeder,
	["haibunreceipt"] = PurchaseReceiptAllocationScenario.Seeder,
	["haibunreservation"] = CustomerReservationScenario.Seeder,
	["haibunflow"] = HaibunFlowScenario.Seeder,
	["logisticsflow"] = LogisticsFlowScenario.Seeder,
	["storeflow"] = StoreFlowScenario.Seeder,
	["totalflow"] = TotalFlowScenario.Seeder,
	["taxguard"] = TaxGuardScenario.Seeder,
	["autoreplenish"] = AutoReplenishScenario.Seeder,
	["haibun-data-mente"] = HaibunDataMenteScenario.Seeder,
	["pointmaster"] = PointMasterScenario.Seeder,
	["pointcampaign"] = PointMasterCampaignScenario.Seeder,
	["pointcampaigntarget"] = PointCampaignTargetScenario.Seeder,
	["pointcampaigncalc"] = PointCampaignCalcScenario.Seeder,
	["pointflow"] = PointFlowScenario.Seeder,
	["pointmigration"] = PointMigrationScreenScenario.Seeder,
	["customerprofile"] = CustomerProfileScenario.Seeder,
	["aiquery"] = AiQueryScenario.Seeder,
	["switchdb"] = SwitchDbScenario.Seeder,
};

var name = args.FirstOrDefault(x => !x.StartsWith('-'));

// デモ用DBの作成。CvServer・Viewを使わず、空のDBファイルへ直接投入する（Doc/test/UatVm/DemoSeeder.cs）。
//   UatVm demoseed --sqlite <demo-*.db> [--recreate]
if (string.Equals(name, "demoseed", StringComparison.OrdinalIgnoreCase)) {
	if (Option("--sqlite") is not { } demoPath) {
		Console.Error.WriteLine("demoseed には --sqlite <demo-*.db> を指定してください。");
		return 2;
	}
	try {
		UatVm.Seed.DemoSeeder.Run(demoPath, Flag("--recreate"), Console.WriteLine);
		Console.WriteLine("VERDICT: PASS");
		return 0;
	}
	catch (Exception ex) {
		Console.Error.WriteLine(ex);
		Console.WriteLine("VERDICT: FAIL (demoseed)");
		return 1;
	}
}

if (string.IsNullOrEmpty(name) || !scenarios.TryGetValue(name, out var scenario)) {
	Console.Error.WriteLine($"使い方: UatVm <scenario> [options]");
	Console.Error.WriteLine($"  scenario : {string.Join(" | ", scenarios.Keys)}");
	Console.Error.WriteLine("  demoseed           デモ用DBを作成する（--sqlite <demo-*.db> 必須、--recreate で同名DBを削除して作り直す）");
	Console.Error.WriteLine("  --url <url>        接続先CvServer（既定: appsettings.jsonの値）");
	Console.Error.WriteLine("  --manage-server    CvServerの起動と終了(Ctrl+C相当)をハーネスが行う");
	Console.Error.WriteLine("  --month <yyyy/MM>  請求月（billing）");
	Console.Error.WriteLine("  --code <code>      対象取引先コード（billing）");
	Console.Error.WriteLine("  --from <yyyy/MM>   再集計の開始年月（resummaryall、既定: 期首年月）");
	Console.Error.WriteLine("  --to <yyyy/MM>     再集計の終了年月（resummaryall、既定: 当月）");
	Console.Error.WriteLine("  --no-execute       更新を伴う実行を省き、入力検証だけ行う");
	Console.Error.WriteLine("  --no-seed          網羅データの投入を省く（前回投入済みを再利用）");
	Console.Error.WriteLine("  --sqlite <path>    テスト用SQLite（共有開発DBを変更しない）");
	Console.Error.WriteLine("  --hide-views       Viewを表示しない");
	Console.Error.WriteLine("  --out <dir>        画像・結果の出力先（menulayout）");
	Console.Error.WriteLine("  --filter <文字列>  View型名・メニュー名の部分一致で対象を絞る（menulayout）");
	Console.Error.WriteLine("  --include-sub      Views.Sub の子画面も既定状態で撮る（menulayout）");
	Console.Error.WriteLine("  --theme dark       ダークテーマで表示する");
	Console.Error.WriteLine("  --switch-to <接続名> DB切替の移動先（switchdb、既定: MariaDb。PostgreSQLは Postgres）");
	Console.Error.WriteLine("  --verify-only      移行せず、前回の移行結果を照合だけする（switchdb）");
	Console.Error.WriteLine("  --fire-at <HH:mm:ss> 同日の壁時計時刻まで待ってから実行する（manuallockrace）");
	Console.Error.WriteLine("  --race-label <名前>  証跡・記録上の自分の名前、例 A/B（manuallockrace、既定は請求計算役、Bのみ支払計算役）");
	return 2;
}

string? Option(string key) {
	var i = Array.FindIndex(args, x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
	return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
bool Flag(string key) => args.Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));

if (Option("--month") is { } month) BillingCalculationScenario.BillingMonth = month;
if (Option("--code") is { } code) BillingCalculationScenario.TokuiCode = code;
if (Option("--from") is { } from) ResummaryAllScenario.YearMonthFrom = from;
if (Option("--to") is { } to) ResummaryAllScenario.YearMonthTo = to;
if (Flag("--no-execute")) BillingCalculationScenario.Execute = false;
if (Option("--out") is { } outDir) MenuLayoutScenario.OutputDirectory = Path.GetFullPath(outDir);
if (Option("--filter") is { } filter) MenuLayoutScenario.Filter = filter;
if (Flag("--search")) MenuLayoutScenario.RunSearch = true;
if (Flag("--include-sub")) MenuLayoutScenario.IncludeSubViews = true;
if (Option("--switch-to") is { } switchTo) SwitchDbScenario.ToConnection = switchTo;
if (Flag("--verify-only")) SwitchDbScenario.VerifyOnly = true;
// democapture: デモ動画の画面録画（--cuts menu,input_hachu など、--capture-out 出力先）
if (Option("--cuts") is { } cutList) DemoCaptureScenario.Cuts = cutList;
if (Option("--capture-out") is { } captureOut) DemoCaptureScenario.OutputDirectory = Path.GetFullPath(captureOut);

// manuallockrace: 2プロセスを同一の壁時計時刻で発火させるための同期パラメータ（Run-ManualLockRace.ps1が渡す）。
if (Option("--race-label") is { } raceLabel) ManualLockRaceScenario.RaceLabel = raceLabel;
if (Option("--fire-at") is { } fireAtRaw) {
	if (!TimeSpan.TryParse(fireAtRaw, out var timeOfDay)) {
		Console.Error.WriteLine($"--fire-at の形式が不正です（HH:mm:ss を指定してください）: {fireAtRaw}");
		return 2;
	}
	var fireAt = DateTime.Today + timeOfDay;
	// 深夜跨ぎの保険: 23:59:40 に起動して +40秒を渡すと当日の 00:00:20 は過去になり、
	// 両プロセスが待たずに即撃って同期が崩れる。大きく過去なら翌日として解釈する。
	if (fireAt < DateTime.Now.AddHours(-12)) {
		fireAt = fireAt.AddDays(1);
	}
	ManualLockRaceScenario.FireAt = fireAt;
}

var options = new VmHost.Options {
	ScenarioName = name.ToLowerInvariant(),
	ServerUrl = Option("--url"),
	ShowViews = !Flag("--hide-views"),
	ManageServer = Flag("--manage-server"),
	Seed = Flag("--no-seed") ? null : seeders.GetValueOrDefault(name),
	SqlitePath = Option("--sqlite"),
	DarkTheme = string.Equals(Option("--theme"), "dark", StringComparison.OrdinalIgnoreCase),
};

// manuallockrace は同一秒に2プロセスが起動しうるため、既定の証跡ファイル名(<scenario>-<yyyyMMdd-HHmmss>.jsonl)
// では衝突しかねない。race-labelとミリ秒・PIDを含めた専用の名前にして衝突を避ける
// （ハーネス本体(VmHost)は変更せず、公開済みのOptions.EvidencePathへ設定するだけで足りる）。
if (string.Equals(options.ScenarioName, "manuallockrace", StringComparison.OrdinalIgnoreCase)) {
	var label = string.IsNullOrWhiteSpace(ManualLockRaceScenario.RaceLabel) ? "unlabeled" : ManualLockRaceScenario.RaceLabel;
	var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
	var fileName = $"{options.ScenarioName}-{label}-{stamp}-pid{Environment.ProcessId}.jsonl";
	// baseDir(CvWpfclientフォルダ)がカレントディレクトリになった後に解決されるため、そこからの相対パスで指定する。
	options.EvidencePath = Path.Combine("..", "Doc", "test", "UatVm", "out", fileName);
}

var failures = VmHost.Run(options, scenario);
Console.WriteLine(failures == 0 ? "VERDICT: PASS" : $"VERDICT: FAIL ({failures} 件)");
return failures == 0 ? 0 : 1;
