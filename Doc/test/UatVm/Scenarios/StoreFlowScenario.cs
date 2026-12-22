using System.Data;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using CvAsset;
using CvBase;
using CvBase.Share;
using CvBaseSqlite;
using CvWpfclient.ViewModels._00System;
using CvWpfclient.ViewModels._06Uriage;
using CvWpfclient.ViewModels._07Haibun;
using CvWpfclient.ViewModels._08Zaiko;
using CvWpfclient.ViewModels._30HHT;
using CvWpfclient.ViewModels._41Logistics;
using CvWpfclient.ViewModels.Sub;
using CvWpfclient.Views._00System;
using CvWpfclient.Views._06Uriage;
using CvWpfclient.Views._07Haibun;
using CvWpfclient.Views._08Zaiko;
using CvWpfclient.Views._30HHT;
using CvWpfclient.Views._41Logistics;
using CvWpfclient.Views.Sub;
using Microsoft.Data.Sqlite;
using UatVm.Seed;

namespace UatVm.Scenarios;

/// <summary>
/// 受注→発注→仕入→配分指示→倉庫へ送信→出荷確定の受信→移動受→店舗間移動→店舗売上→返品→再集計を通しで実行し、
/// フェーズごとの在庫・引当・積送と、伝票の上代・下代を照合する。
/// <para>
/// 期待値は <c>Doc/test/2026-12-22_受注から店舗売上_通しシミュレーション_テスト仕様書.md</c>（P0〜P13、V-01〜V-09、Q-01〜Q-07）。
/// 実行は必ず開発DBの複製で行う（<c>--sqlite &lt;複製DB&gt; --manage-server</c>）。毎回新しい複製を使う。
/// </para>
/// <para>受注・発注・仕入は画面を使わずサーバの登録経路で作る。配分・送受信・移動受・在庫移動・HHT更新・再集計は実画面のViewModelを通す。</para>
/// </summary>
public static class StoreFlowScenario {
	const long W = 3, S1 = 36, S2 = 46, S3 = 254, T = 139;
	const string ScreenRoot = "..\\Doc\\test\\UatVm\\out";
	static readonly long[] Places = [W, S1, S2, S3];
	static readonly string[] PlaceNames = ["W", "S1", "S2", "S3"];

	sealed record Sku(string Key, long Id_Shohin, string Code_Shohin, long Id_Col, string Code_Col, long Id_Siz, string Code_Siz, string Jan, int Jodai, int Gedai);
	static readonly Sku[] Skus = [
		new("A1", 10063, "824264001", 1108, "10", 795, "3", "8242640013107", 21000, 8400),
		new("A2", 10063, "824264001", 1108, "10", 794, "4", "8242640014104", 21000, 8400),
		new("B1", 10076, "824264014", 1108, "10", 797, "1", "8242640141107", 13500, 5400),
		new("B2", 10076, "824264014", 1108, "10", 795, "3", "8242640143101", 13500, 5400),
		new("C1", 10055, "824254005", 1130, "32", 797, "1", "8242540051322", 16000, 1932),
		new("C2", 10055, "824254005", 1139, "41", 796, "2", "8242540052411", 16000, 1932),
	];
	// 追加ケース専用（本流では使わないSKU）
	static readonly Sku X = new("X", 10055, "824254005", 1130, "32", 796, "2", "8242540052329", 16000, 1932);
	static readonly Sku Y = new("Y", 10055, "824254005", 1139, "41", 797, "1", "8242540051414", 16000, 1932);

	static string? _dbPath;
	static string? _baseFolder;
	static MasterShain _shain = new();
	static MasterTokui _uriShi = new();
	static MasterShiire _shiire = new();
	static Dictionary<long, MasterTokui> _tokui = [];
	static Encoding? _cp932;
	static int _serial;

	/// <summary>店舗3件を直営店へ変え、物流連携を設定する（複製DBだけ）</summary>
	public static void Seeder(string dbPath) {
		if (DevDb.IsDevDb(dbPath)) throw new InvalidOperationException("storeflow は開発DB本体を更新しません。--sqlite で複製DBを指定してください。");
		_dbPath = dbPath;
		_baseFolder = Path.Combine(Path.GetTempPath(), "cv10-uatvm-storeflow-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
		Directory.CreateDirectory(_baseFolder);
		using var connection = Connection();
		connection.Open();
		var db = new ExDatabaseSqlite(connection) { KeepConnectionAlive = true };
		SeedSchema.ApplyMigrations(db, m => Console.WriteLine($"[seed] {m}"));
		if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM SummaryStock WHERE Id_Shohin IN (10055,10063,10076)") > 0) {
			throw new InvalidOperationException("対象商品の在庫集計が既にあります。新しい複製DBで実行してください。");
		}
		db.BeginTransaction(IsolationLevel.Serializable);
		db.Execute($"UPDATE MasterTokui SET TenType=6, Vdu={Common.GetVdate()} WHERE Id IN ({S1},{S2},{S3}) AND TenType=3");
		foreach (var (name, value) in new[] {
			(MasterConfig.NameLogisticsBaseFolder, _baseFolder), (MasterConfig.NameLogisticsTargetSoko, "008000"),
			(MasterConfig.NameLogisticsLinkCode, "WMS"), (MasterConfig.NameLogisticsEncoding, "shift_jis"),
			(MasterConfig.NameLogisticsFileFormat, LogisticsFileFormat.Cv10V1),
		}) {
			var row = db.Fetch<MasterConfig>("where Category=@0 AND Name=@1", MasterConfig.CategoryLogistics, name).FirstOrDefault();
			if (row == null) db.Insert(new MasterConfig { Category = MasterConfig.CategoryLogistics, Name = name, Val = value, Vdc = Common.GetVdate(), Vdu = Common.GetVdate() });
			else { row.Val = value; row.Vdu = Common.GetVdate(); db.Update(row); }
		}
		db.CompleteTransaction();
		_shain = db.Fetch<MasterShain>("order by Id").First();
		_shiire = db.Fetch<MasterShiire>("where Id=4").Single();
		_uriShi = db.Fetch<MasterTokui>($"where TenType=3 AND IsZaiko=1 AND Id NOT IN ({S1},{S2},{S3}) order by Id").First();
		_tokui = db.Fetch<MasterTokui>($"where Id IN ({W},{S1},{S2},{S3},{T},{_uriShi.Id})").ToDictionary(x => x.Id);
		_tenTypes = db.Fetch<MasterTokui>("").ToDictionary(x => x.Id, x => x.TenType);
	}

	public static async Task RunAsync(VmSession session) {
		var screens = Path.Combine(Path.GetFullPath(ScreenRoot), "storeflow_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
		Directory.CreateDirectory(screens);
		session.SetDialogResponder(r => r.Button is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK);
		try {
			await MainFlowAsync(session, screens);
			await VariantsAsync(session, screens);
		}
		finally {
			session.SetDialogResponder(null);
			if (_baseFolder != null && Directory.Exists(_baseFolder)) {
				CopyTree(_baseFolder, Path.Combine(screens, "files"));
				Directory.Delete(_baseFolder, recursive: true);
			}
		}
	}

	static async Task MainFlowAsync(VmSession session, string screens) {
		int[] zero = [0, 0, 0, 0, 0, 0];
		var stores = _tokui.Where(x => x.Key is S1 or S2 or S3).All(x => x.Value is { TenType: 6, IsZaiko: 1 });
		session.Check("P0:店舗は直営店・倉庫0・卸先1", stores && _tokui[W].TenType == 0 && _tokui[T].TenType == 1);
		var masterBefore = await MasterPricesAsync(session);
		session.Check("P0:マスタの上代・下代", masterBefore.SequenceEqual(["10055:16000:1932", "10063:21000:8400", "10076:13500:5400"]), new { masterBefore });
		await StockAsync(session, "P0", [zero, zero, zero, zero]);

		// 上代一括変更（確定済み伝票をサーバへ登録し DerivedJodai へ展開させる）
		var jodai = await session.InsertAsync(new TranJodai {
			DenDay = "20261001", Kubun = 1, TaishoType = 0, Title = "UAT storeflow", DayFrom = "20261015", DayTo = "20261031", Status = 1, FixDay = "20261001",
			Id_Shain = _shain.Id, ShopCnt = 1, MeisaiCnt = 1,
			Jshop = [new TranJodaiShop { Id_Tenpo = S1, Code_Tenpo = _tokui[S1].Code, DayFrom = "20261015", DayTo = "20261031" }],
			Jmeisai = [new TranJodaiMeisai { No = 1, Id_Shohin = 10076, Code_Shohin = "824264014", JodaiOld = 13500, JodaiNew = 10800, RateOff = 20 }],
		});
		var derived = await session.QueryAsync<DerivedJodai>($"where Id_Tran={jodai.Id}");
		if (!session.Check("準備:上代変更がS1・商品Bだけに展開", derived.Count == 1 && derived[0].Id_Tenpo == S1 && derived[0].Id_Shohin == 10076 && derived[0].Jodai == 10800
			&& derived[0].DayFrom == "20261015" && derived[0].DayTo == "20261031", new { derived })) return;

		// ---- P1 受注 ----
		int[] order = [4, 0, 6, 0, 5, 0];
		int[] orderTanka = [13230, 13230, 8505, 8505, 10080, 10080];
		var juchu = await session.InsertAsync(Fill(new Tran12Jyuchu {
			DenDay = "20261001", NouhinDay = "20261008", Id_Tokui = T, VTokui = View(T), Id_Soko = W, VSoko = View(W), Kubun = (int)EnumJuchu.Juchu, Rate = 63,
		}, order, orderTanka));
		await SlipAsync<Tran12Jyuchu>(session, "P1 受注", juchu.Id, order, 154350, 245000, 75660);
		await StockAsync(session, "P1", [zero, zero, zero, zero]);

		// ---- P2 発注 / P3 仕入 ----
		int[] buy = [20, 10, 20, 10, 15, 10];
		int[] buyTanka = [8400, 8400, 5400, 5400, 2000, 2000];
		var hachu = await session.InsertAsync(Fill(new Tran13Hachu {
			DenDay = "20261001", NouhinDay = "20261005", Id_Soko = W, VSoko = View(W), Id_Shiire = _shiire.Id,
			VShiire = new CodeNameView(_shiire.Id, _shiire.Code, _shiire.Name), Kubun = 10, Rate = 100,
		}, buy, buyTanka));
		await SlipAsync<Tran13Hachu>(session, "P2 発注", hachu.Id, buy, 464000, 1435000, 462300);
		await StockAsync(session, "P2", [zero, zero, zero, zero]);
		var purchase = Purchase("20261005", hachu.Id, Skus.Select((s, i) => (s, buy[i], buyTanka[i])));
		purchase = await session.InsertAsync(purchase);
		await SlipAsync<Tran03Shiire>(session, "P3 仕入", purchase.Id, buy, 464000, 1435000, 462300);
		await StockAsync(session, "P3", [buy, zero, zero, zero]);
		session.CheckEqual("J-08 P3:発注が完了", 1, (await ByIdAsync<Tran13Hachu>(session, hachu.Id)).EndFlag);

		// ---- P4 受注配分・在庫配分 ----
		int[] a1 = [5, 3, 4, 3, 3, 3], a2 = [4, 2, 4, 2, 2, 2], a3 = [2, 1, 2, 1, 2, 1];
		foreach (var code in Skus.Select(s => s.Code_Shohin).Distinct()) {
			var view = session.OpenView<SalesOrderAllocationInputView, SalesOrderAllocationInputViewModel>();
			view.Input($"P4:受注配分 {code}", vm => {
				vm.SokoCode = "008000"; vm.ShohinCode = code; vm.JuchuDayFrom = new DateTime(2026, 10, 1); vm.JuchuDayTo = new DateTime(2026, 10, 1);
				vm.TokuiCodeFrom = vm.TokuiCodeTo = _tokui[T].Code; vm.ShijiDay = new DateTime(2026, 10, 6); vm.NouhinDay = new DateTime(2026, 10, 8);
			});
			await view.RunAsync($"P4:受注配分検索 {code}", vm => vm.DoSearchCommand);
			view.Run($"P4:在庫内で読込 {code}", vm => vm.FillByStockCommand);
			if (code == "824264014") await CaptureAsync(session, view.View, screens, "01_P4_SalesOrderAllocation");
			await view.RunAsync($"P4:受注配分登録 {code}", vm => vm.DoRegisterCommand);
		}
		// 配分先は複数選択ダイアログで選ぶ。モーダルのため、ダイアログ確定後に呼ばれる行追加処理を直接呼ぶ
		var syncRows = typeof(InventoryAllocationInputViewModel).GetMethod("SyncRows", BindingFlags.Instance | BindingFlags.NonPublic)
			?? throw new InvalidOperationException("SyncRows が見つかりません。");
		foreach (var code in Skus.Select(s => s.Code_Shohin).Distinct()) {
			var view = session.OpenView<InventoryAllocationInputView, InventoryAllocationInputViewModel>();
			view.Input($"P4:在庫配分 {code}", vm => { vm.SokoCode = "008000"; vm.ShohinCodeFrom = vm.ShohinCodeTo = code; });
			await view.RunAsync($"P4:在庫配分検索 {code}", vm => vm.DoSearchCommand);
			await view.RunAsync($"P4:配分入力へ {code}", vm => vm.GoToEditCommand);
			view.Input($"P4:配分数 {code}", vm => {
				vm.ShijiDay = new DateTime(2026, 10, 6); vm.NouhinDay = new DateTime(2026, 10, 8);
				syncRows.Invoke(vm, [new List<MasterTokui> { _tokui[S1], _tokui[S2], _tokui[S3] }]);
				foreach (var (store, qty) in new[] { (S1, a1), (S2, a2), (S3, a3) }) {
					var row = vm.Rows.Single(r => r.Id_Tenpo == store);
					for (var i = 0; i < Skus.Length; i++) {
						if (Skus[i].Code_Shohin != code) continue;
						row.Cells.Single(c => c.Sku.Id_Col == Skus[i].Id_Col && c.Sku.Id_Siz == Skus[i].Id_Siz).Su = qty[i];
					}
				}
			});
			if (code == "824264014") await CaptureAsync(session, view.View, screens, "02_P4_InventoryAllocation");
			await view.RunAsync($"P4:在庫配分登録 {code}", vm => vm.DoRegisterCommand);
		}
		var haibun = await session.QueryAsync<TranHaibun>($"where Id_Soko={W} AND DenDay='20261006' order by Id");
		session.CheckEqual("P4:配分21行", 21, haibun.Count);
		foreach (var (store, name, qty, kin, jodaiSum, gedaiSum) in new[] {
			(T, "T", order, 154350L, 245000L, 75660L), (S1, "S1", a1, 358500L, 358500L, 116592L),
			(S2, "S2", a2, 271000L, 271000L, 90528L), (S3, "S3", a3, 151500L, 151500L, 47196L) }) {
			var rows = haibun.Where(h => h.Id_Tenpo == store).ToList();
			var got = Skus.Select(s => rows.Where(h => Is(h, s)).Sum(h => h.Su)).ToArray();
			var actual = new { Kingaku = rows.Sum(h => (long)h.Su * h.Tanka), KingakuCol = rows.Sum(h => (long)h.Kingaku), Jodai = rows.Sum(h => (long)h.Su * h.Jodai), Gedai = rows.Sum(h => (long)h.Su * h.Gedai) };
			session.Check($"P4:配分 {name} 数量・金額・上代・下代", got.SequenceEqual(qty) && actual.Kingaku == kin && actual.KingakuCol == kin && actual.Jodai == jodaiSum && actual.Gedai == gedaiSum, new { got, qty, actual });
		}
		int[] reserve = [15, 6, 16, 6, 12, 6];
		await StockAsync(session, "P4", [buy, zero, zero, zero], reserveW: reserve);
		if (haibun.Count != 21) return;

		// ---- P5 送信 ----
		var orderFile = await SendAsync(session, screens, "P5", new DateTime(2026, 10, 8), haibun.Select(h => h.Id), "03_P5_Send");
		if (orderFile == null) return;
		session.Check("P5:区分・単価・上代・下代が配分と一致", haibun.All(h => {
			var f = orderFile[h.Id];
			return F(f, "区分") == (h.Id_Tenpo == T ? "20" : "10") && F(f, "指示数") == h.Su.ToString() && F(f, "単価") == h.Tanka.ToString()
				&& F(f, "上代") == h.Jodai.ToString() && F(f, "下代") == h.Gedai.ToString();
		}), new { columns = LogisticsFileFormat.Columns(LogisticsDataKind.ORDER), first = orderFile.Values.First().RawText });
		await StockAsync(session, "P5", [buy, zero, zero, zero], reserveW: reserve);

		// ---- P6 出荷確定 ----
		string?[] Fix(TranHaibun h, int su, int shortSu, string day, string memo, Dictionary<long, LogisticsCsvLine> file) => [LogisticsDataKind.ORDERFIX,
			F(file[h.Id], "区分"), h.Id.ToString(), day, F(file[h.Id], "倉庫CD"), F(file[h.Id], "出荷先CD"), F(file[h.Id], "商品CD"), F(file[h.Id], "色CD"),
			F(file[h.Id], "サイズCD"), F(file[h.Id], "JAN"), su.ToString(), shortSu.ToString(), "INV-" + h.Id, memo];
		int ShortOf(TranHaibun h) => (h.Id_Tenpo == S1 && Is(h, Skus[2])) || (h.Id_Tenpo == S3 && Is(h, Skus[5])) ? 1 : 0;
		var batch = await ReceiveAsync(session, screens, "P6", [.. haibun.Select(h => Fix(h, h.Su - ShortOf(h), ShortOf(h), "20261008", "", orderFile))], "04_P6_Receive");
		session.Check("P6:バッチ 21行すべて反映", batch is { Status: (int)EnumLogisticsReceiveStatus.Applied, OkCount: 21, ErrorCount: 0 }, new { batch?.Status, batch?.OkCount, batch?.ErrorCount });
		var done = await session.QueryAsync<TranHaibun>($"where Id IN ({string.Join(",", haibun.Select(h => h.Id))})");
		session.Check("P6:配分21行完了・確定59・欠品2・伝票Idあり", done.All(h => h.EndFlag == 1 && h.RelateNo2 > 0) && done.Sum(h => h.JitsuSu) == 59 && done.Sum(h => h.ShortSu) == 2,
			new { jitsu = done.Sum(h => h.JitsuSu), shortSu = done.Sum(h => h.ShortSu) });
		var uriage = await session.QueryAsync<Tran00Uriage>($"where Id_Soko={W} AND Id_Tokui={T} AND DenDay='20261008'");
		var outs = (await session.QueryAsync<Tran10IdoOut>($"where Id_Soko={W} AND DenDay='20261008'")).Where(x => x.Id_Ido is S1 or S2 or S3).ToDictionary(x => x.Id_Ido);
		if (!session.Check("P6:出荷売上1・移動出庫3", uriage.Count == 1 && outs.Count == 3, new { uriage = uriage.Count, outs = outs.Count })) return;
		session.CheckEqual("P6:出荷売上のRelateNo1=受注Id", (long)juchu.Id, (long)uriage[0].RelateNo1);
		int[] r1 = [5, 3, 3, 3, 3, 3], r3 = [2, 1, 2, 1, 2, 0], shipped = [5, 4, 5, 4, 3, 5];
		await SlipAsync<Tran00Uriage>(session, "P6 出荷売上T", uriage[0].Id, order, 154350, 245000, 75660);
		await SlipAsync<Tran10IdoOut>(session, "P6 移動出庫S1", outs[S1].Id, r1, 345000, 345000, 111192);
		await SlipAsync<Tran10IdoOut>(session, "P6 移動出庫S2", outs[S2].Id, a2, 271000, 271000, 90528);
		await SlipAsync<Tran10IdoOut>(session, "P6 移動出庫S3", outs[S3].Id, r3, 135500, 135500, 45264);
		await StockAsync(session, "P6", [shipped, zero, zero, zero], [zero, r1, a2, r3]);
		session.Check("Q-01:配分確定の伝票ヘッダに上代合計・下代合計がある", uriage[0].JodaiTotal == 245000 && uriage[0].GedaiTotal == 75660 && outs[S1].JodaiTotal == 345000 && outs[S1].GedaiTotal == 111192,
			new { uriage = new { uriage[0].JodaiTotal, uriage[0].GedaiTotal }, s1 = new { outs[S1].JodaiTotal, outs[S1].GedaiTotal } });
		var line = outs[S1].Jmeisai![0];
		session.Check("Q-02:配分確定の移動出庫に倉庫・移動先・商品コードがある", outs[S1].VSoko?.Cd == "008000" && outs[S1].VIdo?.Cd == _tokui[S1].Code && line.Code_Shohin.Length > 0,
			new { soko = outs[S1].VSoko?.Cd, ido = outs[S1].VIdo?.Cd, shohin = line.Code_Shohin });
		var (unreceivedAll, unreceivedSoko) = (Unreceived("", "2026/10/08").Count, Unreceived("008000", "2026/10/08").Count);
		session.Check("Q-02:移動未受リストは倉庫コードで絞っても漏れない", unreceivedAll == 17 && unreceivedSoko == 17, new { unreceivedAll, unreceivedSoko });
		session.Check("Q-04:全量出荷した受注が完了になる", (await ByIdAsync<Tran12Jyuchu>(session, juchu.Id)).EndFlag == 1, new { (await ByIdAsync<Tran12Jyuchu>(session, juchu.Id)).EndFlag });

		// ---- P7 移動受 ----
		foreach (var (store, name, qty, jodaiSum, gedaiSum) in new[] { (S1, "S1", r1, 345000L, 111192L), (S2, "S2", a2, 271000L, 90528L), (S3, "S3", r3, 135500L, 45264L) }) {
			var id = await UkeAsync(session, $"P7:{name}", outs[store], "20261009", store == S1 ? screens : null, "05_P7_Uke");
			await SlipAsync<Tran11IdoIn>(session, $"P7 移動受{name}", id, qty, jodaiSum, jodaiSum, gedaiSum);
		}
		await StockAsync(session, "P7", [shipped, r1, a2, r3]);

		// ---- P8 店舗間積送（HHT移動出） / P9 移動受 ----
		await HhtAsync(session, "P8", "2026/10/12", [Hht(4, "20261012", S1, Skus[0], 2, 8400, S3), Hht(4, "20261012", S1, Skus[3], 1, 5400, S3)], screens, "06_P8_Hht");
		var between = (await session.QueryAsync<Tran10IdoOut>($"where Id_Soko={S1} AND Id_Ido={S3} AND DenDay='20261012'")).SingleOrDefault();
		if (!session.Check("P8:移動出庫1伝票", between != null)) return;
		int[] move = [2, 0, 0, 1, 0, 0], s1p8 = [3, 3, 3, 2, 3, 3];
		await SlipAsync<Tran10IdoOut>(session, "P8 店舗間 S1→S3", between!.Id, move, 22200, 55500, 22200);
		await StockAsync(session, "P8", [shipped, s1p8, a2, r3], [zero, zero, zero, move]);
		var ukeId = await UkeAsync(session, "P9:S3", between, "20261013", null, "");
		await SlipAsync<Tran11IdoIn>(session, "P9 移動受S3", ukeId, move, 22200, 55500, 22200);
		int[] s3p9 = [4, 1, 2, 2, 2, 0];
		await StockAsync(session, "P9", [shipped, s1p8, a2, s3p9]);

		// ---- P10 即時移動 ----
		var sheet = session.OpenView<StockIdoInputView, StockIdoInputViewModel>();
		sheet.Input("P10:条件", vm => { vm.SokoCode = _tokui[S2].Code; vm.IdoSokoCode = _tokui[S3].Code; vm.DenDayText = "2026/10/14"; vm.ShohinCodeFrom = vm.ShohinCodeTo = "824254005"; vm.ShainCode = _shain.Code; });
		await sheet.RunAsync("P10:検索", vm => vm.SearchCommand);
		sheet.Input("P10:C2 1点", vm => vm.Rows.Single(r => r.Id_Col == Skus[5].Id_Col && r.Id_Siz == Skus[5].Id_Siz).InputSu = 1);
		await CaptureAsync(session, sheet.View, screens, "07_P10_StockIdo");
		await sheet.RunAsync("P10:登録", vm => vm.RegisterCommand);
		int[] s2p10 = [4, 2, 4, 2, 2, 1], s3p10 = [4, 1, 2, 2, 2, 1];
		await SlipAsync<Tran05Ido>(session, "P10 即時移動 S2→S3", sheet.Vm.RegisteredDenId, [0, 0, 0, 0, 0, 1], 1932, 16000, 1932);
		await StockAsync(session, "P10", [shipped, s1p8, s2p10, s3p10]);

		// ---- P11 店舗売上（HHT） ----
		await HhtAsync(session, "P11", "2026/10/15", [
			Hht(1, "20261015", S1, Skus[0], 1, 21000), Hht(1, "20261015", S1, Skus[2], 2, 10800),
			Hht(1, "20261015", S2, Skus[2], 1, 13500), Hht(1, "20261015", S2, Skus[4], 2, 16000),
			Hht(1, "20261015", S3, Skus[0], 1, 21000), Hht(1, "20261015", S3, Skus[5], 1, 16000),
		], null, "");
		var sales = (await session.QueryAsync<Tran01Tenuri>($"where DenDay='20261015' AND Id_Tenpo IN ({S1},{S2},{S3})")).ToLookup(x => x.Id_Tenpo);
		if (!session.Check("P11:店舗売上3伝票", sales.Count == 3 && sales.All(g => g.Count() == 1), new { count = sales.Count })) return;
		await SlipAsync<Tran01Tenuri>(session, "P11 店舗売上S1（セール）", sales[S1].Single().Id, [1, 0, 2, 0, 0, 0], 42600, 42600, 19200);
		await SlipAsync<Tran01Tenuri>(session, "P11 店舗売上S2", sales[S2].Single().Id, [0, 0, 1, 0, 2, 0], 45500, 45500, 9264);
		await SlipAsync<Tran01Tenuri>(session, "P11 店舗売上S3", sales[S3].Single().Id, [1, 0, 0, 0, 0, 1], 37000, 37000, 10332);
		int[] s1p11 = [2, 3, 1, 2, 3, 3], s2p11 = [4, 2, 3, 2, 0, 1], s3p11 = [3, 1, 2, 2, 2, 0];
		await StockAsync(session, "P11", [shipped, s1p11, s2p11, s3p11]);

		// ---- P12 店舗返品（正の数量） ----
		var henpin = Fill(new Tran01Tenuri { DenDay = "20261016", Id_Tenpo = S1, VTenpo = View(S1), Id_Soko = S1, VSoko = View(S1), Kubun = (int)EnumUri01.Henpin }, [0, 0, 1, 0, 0, 0], [0, 0, 10800, 0, 0, 0]);
		henpin.Jmeisai![0].Jodai = 10800;
		henpin.JodaiTotal = 10800;
		henpin = await session.InsertAsync(henpin);
		await SlipAsync<Tran01Tenuri>(session, "P12 店舗返品S1", henpin.Id, [0, 0, 1, 0, 0, 0], 10800, 10800, 5400);
		session.CheckEqual("P12:返品のCalcFlag", -1, (await ByIdAsync<Tran01Tenuri>(session, henpin.Id)).CalcFlag);
		int[][] last = [shipped, [2, 3, 2, 2, 3, 3], s2p11, s3p11];
		await StockAsync(session, "P12", last);
		var monthly = await MonthlyAsync(session);
		foreach (var (place, name, expected) in new[] { (W, "W", (85, 59, 0, 26)), (S1, "S1", (20, 5, 0, 15)), (S2, "S2", (16, 4, 0, 12)), (S3, "S3", (12, 2, 0, 10)) }) {
			var rows = monthly.Where(x => x.Id_Soko == place).ToList();
			session.CheckEqual($"§5.2 {name} 入庫・出庫・積送・在庫", expected, (rows.Sum(x => x.InQty), rows.Sum(x => x.OutQty), rows.Sum(x => x.TransitQty), rows.Sum(x => x.Su)));
		}

		// ---- P13 再集計 ----
		var before = await SnapshotAsync(session);
		var rebuild = session.OpenView<StockKakeUpdateView, StockKakeUpdateViewModel>();
		await rebuild.RunAsync("P13:初期化", vm => vm.InitCommand);
		rebuild.Input("P13:在庫のみ 2026/10", vm => { vm.YearMonthFrom = vm.YearMonthTo = "2026/10"; vm.UpdateTarget = "在庫のみ"; });
		await rebuild.RunAsync("P13:実行", vm => vm.ExecuteCommand);
		session.Check("P13:再集計完了", rebuild.Vm.ProgressValue == 100 && rebuild.Vm.StatusMessage.Contains("完了", StringComparison.Ordinal), new { rebuild.Vm.StatusMessage });
		var after = await SnapshotAsync(session);
		session.Check("J-07 P13:再集計の前後で一致", before.SequenceEqual(after), new { rows = before.Count, onlyBefore = before.Except(after), onlyAfter = after.Except(before) });
		await StockAsync(session, "P13", last);
		var masterAfter = await MasterPricesAsync(session);
		session.Check("J-06:商品マスタの上代・下代が不変", masterBefore.SequenceEqual(masterAfter), new { masterAfter });
		var slip = await ByIdAsync<Tran10IdoOut>(session, outs[S1].Id);
		session.Check("J-05:10/08の移動の商品Bは13,500円のまま", slip.Jmeisai!.Where(m => m.Id_Shohin == 10076).All(m => m.Jodai == 13500));
	}

	// ---------------- 追加ケース（本流で使わないSKU X・Y） ----------------

	static async Task VariantsAsync(VmSession session, string screens) {
		await session.InsertAsync(Purchase("20261017", 0, [(X, 8, 1932)]));

		// V-01 売仕店のまま配分・確定
		var u = _uriShi.Id;
		var v1 = await session.InsertAsync(Haibun(EnumHaibun.Zaiko, "20261018", u, X, 3, 0));
		await CommitAsync(session, "V-01", "2026/10/18", (v1.Id, 3));
		var v1Uri = await session.QueryAsync<Tran00Uriage>($"where Id_Tokui={u} AND DenDay='20261018'");
		var v1Out = await session.QueryAsync<Tran10IdoOut>($"where Id_Ido={u} AND DenDay='20261018'");
		var v1Stock = await QtyAsync(session, u, X);
		session.Check("V-01:売仕店は出荷売上になり店舗の在庫・積送は増えない", v1Uri.Count == 1 && v1Uri[0].SuTotal == 3 && v1Out.Count == 0 && v1Stock is { Su: 0, Transit: 0 } && (await QtyAsync(session, W, X)).Su == 5,
			new { uriage = v1Uri.Count, ido = v1Out.Count, v1Stock });

		// V-05・V-06 重複受信と指示数超過
		var h1 = await session.InsertAsync(Haibun(EnumHaibun.Zaiko, "20261019", S1, X, 2, 0));
		var h2 = await session.InsertAsync(Haibun(EnumHaibun.Zaiko, "20261019", S2, X, 2, 0));
		var file = await SendAsync(session, screens, "V-05/06", new DateTime(2026, 10, 19), [h1.Id, h2.Id], null);
		var old = (await session.QueryAsync<TranHaibun>($"where Id_Soko={W} AND Id_Tenpo={T} AND DenDay='20261006' AND EndFlag=1 order by Id")).First();
		if (file != null) {
			var oldBefore = await QtyAsync(session, W, Skus.First(s => Is(old, s)));
			string?[] Row(long id, Sku s, string tenpo, string kubun, int su, int lack) => [LogisticsDataKind.ORDERFIX, kubun, id.ToString(), "20261019", "008000", tenpo,
				s.Code_Shohin, s.Code_Col, s.Code_Siz, s.Jan, su.ToString(), lack.ToString(), "INV", "V-05/06"];
			var batch = await ReceiveAsync(session, screens, "V-05/06", [
				Row(h1.Id, X, _tokui[S1].Code, "10", 2, 0), Row(h2.Id, X, _tokui[S2].Code, "10", 3, 0),
				Row(old.Id, Skus.First(s => Is(old, s)), _tokui[T].Code, "20", old.Su, 0)], "08_V05_V06");
			var lines = batch == null ? [] : await session.QueryAsync<TranLogisticsLine>($"where Id_Batch={batch.Id} order by LineNo");
			session.Check("V-05:確定済みの再受信は E11", lines.FirstOrDefault(l => l.RefId == old.Id)?.ErrorCode == "E11", new { lines = lines.Select(l => new { l.RefId, l.ErrorCode, l.ErrorMsg }) });
			session.CheckEqual("V-05:在庫は二重に減らない", oldBefore, await QtyAsync(session, W, Skus.First(s => Is(old, s))));
			session.Check("V-06:指示数超過は E12、他の伝票は反映、バッチは一部エラー", lines.FirstOrDefault(l => l.RefId == h2.Id)?.ErrorCode == "E12"
				&& batch is { Status: (int)EnumLogisticsReceiveStatus.PartialError, OkCount: 1, ErrorCount: 2 } && await QtyAsync(session, W, X) == new Qty(3, 2, 0) && await QtyAsync(session, S1, X) == new Qty(0, 0, 2),
				new { batch?.Status, batch?.OkCount, batch?.ErrorCount, w = await QtyAsync(session, W, X), s1 = await QtyAsync(session, S1, X) });
		}

		// V-04 在庫不足
		var h4 = await session.InsertAsync(Haibun(EnumHaibun.Zaiko, "20261020", S3, X, 6, 0));
		var v4Before = await QtyAsync(session, W, X);
		var v4Dialogs = await CommitAsync(session, "V-04", "2026/10/20", (h4.Id, 6));
		session.Check("V-04:在庫不足は反映されず伝票も作られない", (await ByIdAsync<TranHaibun>(session, h4.Id)).EndFlag == 0 && await QtyAsync(session, W, X) == v4Before
			&& (await session.QueryAsync<Tran10IdoOut>($"where Id_Ido={S3} AND DenDay='20261020'")).Count == 0, new { v4Before, v4Dialogs });

		// V-07 一部受入 → V-09 受入の削除
		var v7Out = (await session.QueryAsync<Tran10IdoOut>($"where Id_Soko={W} AND Id_Ido={S1} AND DenDay='20261019'")).SingleOrDefault();
		if (session.Check("V-07:出庫伝票がある", v7Out != null)) {
			var uke = Received(v7Out!, "20261020");
			uke.Jmeisai![0].Su = 1;
			var driver = session.OpenView<IdoInputUkeView, IdoInputUkeViewModel>();
			driver.Input("V-07:2点中1点を受入", vm => vm.CurrentEdit = uke);
			await driver.RunAsync("V-07:登録", vm => vm.DoInsertOnDetailTabCommand);
			session.CheckEqual("V-07:在庫+1・積送残1", new Qty(1, 0, 1), await QtyAsync(session, S1, X));
			var list = Unreceived("", "2026/10/19");
			session.Check("V-07:移動未受リストに残1", list.Any(r => Convert.ToInt64(r["denNoText"]) == v7Out!.Id && Convert.ToInt32(r["unreceivedSu"]) == 1), new { list });
			await driver.RunAsync("V-09:削除", vm => vm.DoDeleteOnDetailTabCommand);
			session.CheckEqual("V-09:在庫が戻り積送が復活", new Qty(0, 0, 2), await QtyAsync(session, S1, X));
		}

		// V-08 月またぎ
		var v8 = Line(X, 1, 1, 1932);
		var v8Out = await session.InsertAsync(new Tran10IdoOut { DenDay = "20261031", Id_Soko = W, VSoko = View(W), Id_Ido = S3, VIdo = View(S3), Id_Shain = _shain.Id, SuTotal = 1, KingakuTotal = 1932, Jmeisai = [v8] });
		var v8Mid = await QtyAsync(session, S3, X);
		await UkeAsync(session, "V-08", v8Out, "20261101", null, "");
		var v8Rows = await session.QueryAsync<SummaryStock>($"where Id_Soko={S3} AND {Where(X)} order by SumMonth");
		session.Check("V-08:積送は10月+1・11月−1、在庫は受入時に+1", v8Mid == new Qty(0, 0, 1) && await QtyAsync(session, S3, X) == new Qty(1, 0, 0)
			&& v8Rows.Select(r => (r.SumMonth, r.Su, r.TransitQty)).SequenceEqual([("202610", 0, 1), ("202611", 1, -1)]), new { v8Mid, rows = v8Rows.Select(r => new { r.SumMonth, r.Su, r.TransitQty }) });

		// V-02・V-03 分割入荷と仕入配分
		var hachu = await session.InsertAsync(new Tran13Hachu { DenDay = "20261021", NouhinDay = "20261022", Id_Soko = W, VSoko = View(W), Id_Shiire = _shiire.Id,
			VShiire = new CodeNameView(_shiire.Id, _shiire.Code, _shiire.Name), Id_Shain = _shain.Id, Kubun = 10, Rate = 100, SuTotal = 10, KingakuTotal = 19320, Jmeisai = [Line(Y, 1, 10, 1932)] });
		var p1 = await session.InsertAsync(Haibun(EnumHaibun.Hatsukai, "20261021", S1, Y, 6, (int)hachu.Id));
		var p2 = await session.InsertAsync(Haibun(EnumHaibun.Hatsukai, "20261021", S2, Y, 4, (int)hachu.Id));
		async Task<(int, int, int, int)> ArrivedAsync() {
			var q = await QtyAsync(session, W, Y);
			return ((await ByIdAsync<TranHaibun>(session, p1.Id)).ArrivedSu, (await ByIdAsync<TranHaibun>(session, p2.Id)).ArrivedSu, q.Su, q.Reserve);
		}
		await session.InsertAsync(Purchase("20261022", hachu.Id, [(Y, 7, 1932)]));
		session.CheckEqual("V-02:7点入荷で S1 6・S2 1・在庫7・引当7", (6, 1, 7, 7), await ArrivedAsync());
		var v3 = await CommitAsync(session, "V-03", "2026/10/21", (p2.Id, 2));
		session.Check("V-03:入荷済みを超える確定は取り消される", (await ByIdAsync<TranHaibun>(session, p2.Id)).EndFlag == 0 && await ArrivedAsync() == (6, 1, 7, 7), new { dialogs = v3 });
		await session.InsertAsync(Purchase("20261023", hachu.Id, [(Y, 3, 1932)]));
		session.CheckEqual("V-02:追加3点で S1 6・S2 4・在庫10・引当10", (6, 4, 10, 10), await ArrivedAsync());

		// Q-06 店舗売上入力（実画面）。店舗・倉庫は実際の選択ダイアログで選ぶ
		DenpyoNewButtonScenario.EnsureRangeDialogAutoAnswered();
		EnsureSelectDialogAutoAnswered();
		async Task SelectTenpo(ShopUriageInputViewModel vm, long id) { _pickId = id; await vm.DoSelectTenpoCommand.ExecuteAsync(null); }
		var shop = session.OpenView<ShopUriageInputView, ShopUriageInputViewModel>();
		await shop.WaitAsync("Q-06:一覧取得", vm => vm.ListData.Count > 0);
		shop.Run("Q-06:新規", vm => vm.GoToNewCommand);
		await SelectTenpo(shop.Vm, S2);
		session.CheckEqual("Q-06:店舗を選ぶと倉庫も同じ店舗になる", (S2, _tokui[S2].Code), (shop.Vm.CurrentEdit.Id_Soko, shop.Vm.CurrentEdit.VSoko.Cd));
		await SelectTenpo(shop.Vm, S1);
		session.CheckEqual("Q-06:店舗を選び直すと倉庫も追従する", (S1, _tokui[S1].Code), (shop.Vm.CurrentEdit.Id_Soko, shop.Vm.CurrentEdit.VSoko.Cd));
		shop.Input("Q-06:明細", vm => {
			vm.CurrentEdit.DenDay = "20261024"; vm.CurrentEdit.Memo = "UAT storeflow Q-06";
			vm.EditMeisai.Add(Line(Skus[0], 1, 1, 21000));
		});
		await CaptureAsync(session, shop.View, screens, "09_Q06_ShopUriage");
		var q6Before = await QtyAsync(session, S1, Skus[0]);
		await shop.RunAsync("Q-06:登録", vm => vm.DoInsertOnDetailTabCommand);
		var q6After = await QtyAsync(session, S1, Skus[0]);
		var q6Slip = (await session.QueryAsync<Tran01Tenuri>("where DenDay='20261024' AND Memo='UAT storeflow Q-06'")).SingleOrDefault();
		session.Check("Q-06:画面で登録した店舗売上で店舗在庫が1減る", q6Slip?.Id_Soko == S1 && q6After.Su == q6Before.Su - 1, new { q6Before, q6After, q6Slip?.Id_Soko });

		shop.Run("Q-06b:新規", vm => vm.GoToNewCommand);
		Pick(session, "Q-06b:倉庫の選択", W, () => shop.Vm.DoSelectSokoCommand.Execute(null));
		await SelectTenpo(shop.Vm, S1);
		session.CheckEqual("Q-06b:別に選んだ倉庫は店舗選択で変わらない", W, shop.Vm.CurrentEdit.Id_Soko);
		shop.Input("Q-06c:倉庫を空にして明細を入れる", vm => {
			vm.CurrentEdit.Id_Soko = 0; vm.CurrentEdit.VSoko = new(); vm.CurrentEdit.DenDay = "20261024"; vm.CurrentEdit.Memo = "UAT storeflow Q-06c";
			vm.EditMeisai.Add(Line(Skus[0], 1, 1, 21000));
		});
		await shop.RunAsync("Q-06c:登録", vm => vm.DoInsertOnDetailTabCommand);
		session.CheckEqual("Q-06c:倉庫が空の新規登録も店舗在庫から減る", q6After.Su - 1, (await QtyAsync(session, S1, Skus[0])).Su);

		// 旧データにある「倉庫Id=0」の伝票は、修正しても在庫を動かさない
		var legacy = await session.InsertAsync(Fill(new Tran01Tenuri { DenDay = "20261024", Id_Tenpo = S1, VTenpo = View(S1), Kubun = (int)EnumUri01.Uriage }, [1, 0, 0, 0, 0, 0], [21000, 0, 0, 0, 0, 0]));
		legacy = await ByIdAsync<Tran01Tenuri>(session, legacy.Id);
		var legacyBefore = await QtyAsync(session, S1, Skus[0]);
		shop.Input("Q-06d:倉庫Id=0の伝票を開く", vm => { vm.Current = legacy; vm.SelectedTabIndex = 1; vm.CurrentEdit.Memo = "UAT storeflow Q-06d"; });
		await shop.RunAsync("Q-06d:修正", vm => vm.DoUpdateOnDetailTabCommand);
		var legacyAfter = await ByIdAsync<Tran01Tenuri>(session, legacy.Id);
		session.Check("Q-06d:倉庫Id=0の旧伝票を修正しても在庫は動かない", legacyAfter.Memo == "UAT storeflow Q-06d" && legacyAfter.Id_Soko == 0 && await QtyAsync(session, S1, Skus[0]) == legacyBefore,
			new { legacyAfter.Memo, legacyAfter.Id_Soko, dialogs = session.Dialogs.Select(d => d.Request.Message).TakeLast(3) });

		await StoreIdoAsync(session, screens);

		// Q-07 HHTの店舗返品
		var q7Before = await QtyAsync(session, S1, Skus[2]);
		await HhtAsync(session, "Q-07", "2026/10/25", [Hht(2, "20261025", S1, Skus[2], 1, 10800)], null, "");
		var q7Slip = (await session.QueryAsync<Tran01Tenuri>($"where DenDay='20261025' AND Id_Tenpo={S1}")).SingleOrDefault();
		var q7After = await QtyAsync(session, S1, Skus[2]);
		session.Check("Q-07:HHT店舗返品で店舗在庫が1増える", q7After.Su == q7Before.Su + 1, new { q7Before, q7After, q7Slip?.Kubun, q7Slip?.CalcFlag, q7Slip?.SuTotal, q7Slip?.KingakuTotal });

		// Q-07 続き: 返品1件が同じ実行の正常な売上を巻き込まないか
		var mixBefore = await QtyAsync(session, S2, Skus[2]);
		await HhtAsync(session, "Q-07b", "2026/10/26", [Hht(1, "20261026", S2, Skus[2], 1, 13500), Hht(2, "20261026", S1, Skus[2], 1, 10800)], null, "");
		var mixAfter = await QtyAsync(session, S2, Skus[2]);
		session.Check("Q-07b:返品と同じ実行の店舗売上は計上される", mixAfter.Su == mixBefore.Su - 1, new { mixBefore, mixAfter });
		// 卸返品は倉庫在庫+1、仕入返品は倉庫在庫−1 が正しい
		var oroshiBefore = await QtyAsync(session, W, Skus[2]);
		await HhtAsync(session, "Q-07c", "2026/10/27", [Hht(10, "20261027", W, Skus[2], 1, 8505, T)], null, "");
		var oroshiAfter = await QtyAsync(session, W, Skus[2]);
		var oroshi = (await session.QueryAsync<Tran00Uriage>($"where DenDay='20261027' AND Id_Tokui={T}")).SingleOrDefault();
		session.Check("Q-07c:HHT卸返品で倉庫在庫が1増える", oroshiAfter.Su == oroshiBefore.Su + 1, new { oroshiBefore, oroshiAfter, oroshi?.Kubun, oroshi?.CalcFlag, oroshi?.SuTotal });
		var shiireRow = Hht(6, "20261028", W, Skus[2], 1, 5400);
		shiireRow.ToriSaki = _shiire.Code.PadLeft(8, '0');
		await HhtAsync(session, "Q-07d", "2026/10/28", [shiireRow], null, "");
		var shiireAfter = await QtyAsync(session, W, Skus[2]);
		var shiire = (await session.QueryAsync<Tran03Shiire>($"where DenDay='20261028' AND Id_Shiire={_shiire.Id}")).SingleOrDefault();
		session.Check("Q-07d:HHT仕入返品で倉庫在庫が1減る", shiireAfter.Su == oroshiAfter.Su - 1, new { before = oroshiAfter, shiireAfter, shiire?.Kubun, shiire?.CalcFlag, shiire?.SuTotal });

		// 逐次更新後と再集計後を同じキーで照合する（HHT返品・月またぎを含む）
		var before = await SnapshotAsync(session);
		var rebuild = session.OpenView<StockKakeUpdateView, StockKakeUpdateViewModel>();
		await rebuild.RunAsync("Q-07e:初期化", vm => vm.InitCommand);
		rebuild.Input("Q-07e:在庫のみ 2026/10〜11", vm => { vm.YearMonthFrom = "2026/10"; vm.YearMonthTo = "2026/11"; vm.UpdateTarget = "在庫のみ"; });
		await rebuild.RunAsync("Q-07e:実行", vm => vm.ExecuteCommand);
		var after = await SnapshotAsync(session);
		session.Check("Q-07e:返品後も再集計の前後で在庫が一致", rebuild.Vm.ProgressValue == 100 && before.SequenceEqual(after),
			new { rebuild.Vm.StatusMessage, rows = before.Count, onlyBefore = before.Except(after), onlyAfter = after.Except(before) });
	}

	/// <summary>Q-05 移動入力（積送・即時・受）で、出庫元・移動先に店舗を選んで登録する</summary>
	static async Task StoreIdoAsync(VmSession session, string screens) {
		var s = Skus[2];
		var from0 = await QtyAsync(session, S2, s);
		var to0 = await QtyAsync(session, S3, s);
		var before = (await session.QueryAsync<Tran10IdoOut>("where DenDay='20261029'")).Count + (await session.QueryAsync<Tran05Ido>("where DenDay='20261029'")).Count;
		session.CheckEqual("Q-05:前提（対象日の移動がない）", 0, before);

		var outView = session.OpenView<IdoInputOutView, IdoInputOutViewModel>();
		await outView.WaitAsync("Q-05a:一覧取得", vm => vm.ListData.Count > 0);
		outView.Run("Q-05a:新規", vm => vm.GoToNewCommand);
		Pick(session, "Q-05a:積送の出庫元", S2, () => outView.Vm.DoSelectSokoCommand.Execute(null));
		Pick(session, "Q-05a:積送の移動先", S3, () => outView.Vm.DoSelectIdoCommand.Execute(null));
		session.CheckEqual("Q-05a:選んだ店舗が伝票に入る", $"{S2}/{_tokui[S2].Code}→{S3}/{_tokui[S3].Code}",
			$"{outView.Vm.CurrentEdit.Id_Soko}/{outView.Vm.CurrentEdit.VSoko.Cd}→{outView.Vm.CurrentEdit.Id_Ido}/{outView.Vm.CurrentEdit.VIdo.Cd}");
		outView.Input("Q-05a:明細", vm => { vm.CurrentEdit.DenDay = "20261029"; vm.EditMeisai.Add(Line(s, 1, 1, s.Gedai)); });
		await CaptureAsync(session, outView.View, screens, "10_Q05_IdoOut");
		await outView.RunAsync("Q-05a:登録", vm => vm.DoInsertOnDetailTabCommand);
		var slip = (await session.QueryAsync<Tran10IdoOut>("where DenDay='20261029'")).Single();
		var from1 = await QtyAsync(session, S2, s);
		var to1 = await QtyAsync(session, S3, s);
		session.Check("Q-05a:店舗間の積送で出庫元−1・移動先の積送+1", slip.Id_Soko == S2 && slip.Id_Ido == S3
			&& from1 == from0 with { Su = from0.Su - 1 } && to1 == to0 with { Transit = to0.Transit + 1 }, new { from0, from1, to0, to1 });

		await UkeAsync(session, "Q-05b", slip, "20261029", null, "");
		var to2 = await QtyAsync(session, S3, s);
		session.CheckEqual("Q-05b:移動受で移動先+1・積送が消える", to0 with { Su = to0.Su + 1 }, to2);

		var soku = session.OpenView<IdoInputSokuView, IdoInputSokuViewModel>();
		await soku.WaitAsync("Q-05c:一覧取得", vm => vm.ListData.Count > 0);
		soku.Run("Q-05c:新規", vm => vm.GoToNewCommand);
		Pick(session, "Q-05c:即時の出庫元", S3, () => soku.Vm.DoSelectSokoCommand.Execute(null));
		Pick(session, "Q-05c:即時の移動先", S2, () => soku.Vm.DoSelectIdoCommand.Execute(null));
		soku.Input("Q-05c:明細", vm => { vm.CurrentEdit.DenDay = "20261029"; vm.EditMeisai.Add(Line(s, 1, 1, s.Gedai)); });
		await CaptureAsync(session, soku.View, screens, "11_Q05_IdoSoku");
		await soku.RunAsync("Q-05c:登録", vm => vm.DoInsertOnDetailTabCommand);
		session.CheckEqual("Q-05c:逆向きの即時移動で両店舗の在庫が元に戻る", (from0, to0), (await QtyAsync(session, S2, s), await QtyAsync(session, S3, s)));

		var uke = session.OpenView<IdoInputUkeView, IdoInputUkeViewModel>();
		await uke.WaitAsync("Q-05d:一覧取得", vm => vm.ListData.Count > 0);
		uke.Run("Q-05d:新規", vm => vm.GoToNewCommand);
		Pick(session, "Q-05d:受の出庫元", S1, () => uke.Vm.DoSelectSokoCommand.Execute(null));
		Pick(session, "Q-05d:受の移動先", S3, () => uke.Vm.DoSelectIdoCommand.Execute(null));
		session.CheckEqual("Q-05d:移動受でも選んだ店舗が入る", (S1, S3), (uke.Vm.CurrentEdit.Id_Soko, uke.Vm.CurrentEdit.Id_Ido));
	}

	// ---------------- 選択ダイアログ ----------------

	static Dictionary<long, int> _tenTypes = [];
	static bool _selectHook;
	static long _pickId;
	static HashSet<long> _offered = [];

	/// <summary>選択ダイアログを開き、一覧から id を選んで閉じる。倉庫と店舗が並び、卸先が混ざらないことも見る</summary>
	static void Pick(VmSession session, string name, long id, Action open) {
		_pickId = id;
		_offered = [];
		open();
		session.Check($"{name}:倉庫と店舗が並び、卸先は出ない", new[] { W, S1, S2, S3 }.All(_offered.Contains) && _offered.All(x => _tenTypes[x] is 0 or 3 or 6),
			new { count = _offered.Count, types = _offered.GroupBy(x => _tenTypes[x]).Select(g => $"{g.Key}:{g.Count()}") });
	}

	static void EnsureSelectDialogAutoAnswered() {
		if (_selectHook) return;
		_selectHook = true;
		EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(async (sender, _) => {
			if (sender is not SelectWinView { DataContext: SelectWinViewModel vm }) return;
			for (var i = 0; i < 100 && vm.ListData is not { Count: > 0 }; i++) await Task.Delay(50);
			var rows = (vm.ListData ?? []).Cast<BaseDbClass>().ToList();
			_offered = [.. rows.Select(x => x.Id)];
			var row = rows.FirstOrDefault(x => x.Id == _pickId);
			if (row == null) { vm.ExitCommand.Execute(null); return; }
			vm.Current = row;
			vm.DoSelectCommand.Execute(null);
		}));
	}

	// ---------------- 画面操作 ----------------

	static async Task<Dictionary<long, LogisticsCsvLine>?> SendAsync(VmSession session, string screens, string name, DateTime target, IEnumerable<long> ids, string? capture) {
		var expected = ids.ToHashSet();
		var l02 = session.OpenView<IntegrationDataManualTransmitView, IntegrationDataManualTransmitViewModel>();
		if (!await l02.WaitAsync($"{name}:送信画面", vm => vm.SokoOptions.Count > 0 && !vm.IsProcessing)) return null;
		l02.Input($"{name}:出荷指示", vm => { vm.IsOrder = true; vm.TargetDate = target; });
		await l02.RunAsync($"{name}:対象取得", vm => vm.QueryCommand);
		var got = l02.Vm.Candidates.Select(c => c.RefId).ToHashSet();
		if (!session.Check($"{name}:送信対象{expected.Count}行", got.SetEquals(expected), new { got = got.Count, l02.Vm.StatusMessage })) return null;
		if (capture != null) await CaptureAsync(session, l02.View, screens, capture);
		await l02.RunAsync($"{name}:送信", vm => vm.SendCommand);
		var batch = (await session.QueryAsync<TranLogisticsBatch>($"where Direction=1 AND DataKind='{LogisticsDataKind.ORDER}' order by Id desc")).FirstOrDefault();
		var sent = await session.QueryAsync<TranHaibun>($"where Id IN ({string.Join(",", expected)})");
		if (!session.Check($"{name}:全行 SendFlg=2", batch != null && sent.All(h => h.SendFlg == 2), new { batch?.Status, batch?.Memo })) return null;
		await l02.RunAsync($"{name}:再取得", vm => vm.QueryCommand);
		session.CheckEqual($"{name}:送信後の対象は0行", 0, l02.Vm.Candidates.Count);
		var text = Cp932.GetString(File.ReadAllBytes(Path.Combine(_baseFolder!, LogisticsSettings.SendDir, batch!.FileName)));
		return LogisticsFileFormat.Parse(LogisticsDataKind.ORDER, text).ToDictionary(f => long.Parse(F(f, "指示ID")));
	}

	static async Task<TranLogisticsBatch?> ReceiveAsync(VmSession session, string screens, string name, string?[][] rows, string capture) {
		var recv = Path.Combine(_baseFolder!, LogisticsSettings.ReceiveDir);
		Directory.CreateDirectory(recv);
		var fileName = $"WMS_ORDERFIX_{DateTime.Now:yyyyMMddHHmmssfff}.csv";
		File.WriteAllBytes(Path.Combine(recv, fileName), Cp932.GetBytes(LogisticsFileFormat.BuildFile(LogisticsDataKind.ORDERFIX, rows).Text));
		var l03 = session.OpenView<IntegrationDataManualReceiveView, IntegrationDataManualReceiveViewModel>();
		if (!await l03.WaitAsync($"{name}:受信画面", vm => !vm.IsProcessing && vm.ReceiveFiles.Count == 1 && vm.StatusMessage.StartsWith("取り込むファイルを選んで", StringComparison.Ordinal))) return null;
		await l03.RunAsync($"{name}:取込", vm => vm.ImportCommand);
		async Task<TranLogisticsBatch?> Batch() => (await session.QueryAsync<TranLogisticsBatch>("where Direction=2 AND FileName=@0 order by Id desc", fileName)).FirstOrDefault();
		var batch = await Batch();
		if (!session.Check($"{name}:受信バッチ作成", batch != null, new { l03.Vm.ResultText })) return null;
		l03.Input($"{name}:バッチ選択", vm => vm.SelectedBatch = vm.Batches.First(b => b.Id == batch!.Id));
		if (!await l03.WaitAsync($"{name}:行一覧", vm => !vm.IsProcessing && vm.Lines.Count == rows.Length && vm.Lines.All(l => l.Line.Id_Batch == batch!.Id))) return null;
		await CaptureAsync(session, l03.View, screens, capture);
		await l03.RunAsync($"{name}:反映", vm => vm.ApplyCommand);
		l03.Snapshot($"{name}:反映結果", vm => new { vm.StatusMessage, vm.ResultText });
		return await Batch();
	}

	/// <summary>移動受入力の「出庫伝票から取込」（モーダル選択）が作るのと同じ内容を画面へ入れて登録する</summary>
	static async Task<long> UkeAsync(VmSession session, string name, Tran10IdoOut source, string denDay, string? screens, string capture) {
		session.ClearDialogs();
		var uke = session.OpenView<IdoInputUkeView, IdoInputUkeViewModel>();
		uke.Input($"{name}:移動受", vm => { vm.SelectedTabIndex = 1; vm.CurrentEdit = Received(source, denDay); });
		if (screens != null) await CaptureAsync(session, uke.View, screens, capture);
		await uke.RunAsync($"{name}:登録", vm => vm.DoInsertOnDetailTabCommand);
		session.Check($"{name}:移動受を登録", uke.Vm.CurrentEdit.Id > 0 && uke.Vm.CurrentEdit.RelateNo1 == source.Id, new { uke.Vm.CurrentEdit.Id, dialogs = session.Dialogs.Select(d => d.Request.Message) });
		return uke.Vm.CurrentEdit.Id;
	}

	static Tran11IdoIn Received(Tran10IdoOut source, string denDay) => new() {
		DenDay = denDay, Id_Soko = source.Id_Soko, VSoko = source.VSoko, Id_Ido = source.Id_Ido, VIdo = source.VIdo, Id_Shain = source.Id_Shain, VShain = source.VShain,
		RelateNo1 = source.Id, ManualNo = source.ManualNo, Memo = source.Memo, Jmeisai = [.. source.Jmeisai!.Select(Common.CloneObject)],
	};

	static async Task HhtAsync(VmSession session, string name, string day, TranVulcanHht[] rows, string? screens, string capture) {
		foreach (var (row, i) in rows.Select((r, i) => (r, i))) { row.LineNo = i + 1; row.TotalCnt = rows.Length; row.BackupFileName = $"UAT-{name}.txt"; await session.InsertAsync(row); }
		var hht = session.OpenView<HhtDataUpdateView, HhtDataUpdateViewModel>();
		await hht.RunAsync($"{name}:HHT更新 初期化", vm => vm.InitCommand);
		hht.Input($"{name}:HHT更新 条件", vm => vm.DateFrom = vm.DateTo = day);
		await hht.RunAsync($"{name}:HHT更新 件数", vm => vm.RefreshCountCommand);
		session.CheckEqual($"{name}:HHT未変換の件数", rows.Length, hht.Vm.UnconvertedCount);
		await hht.RunAsync($"{name}:HHT更新", vm => vm.ExecuteCommand);
		if (screens != null) await CaptureAsync(session, hht.View, screens, capture);
		var ymd = day.Replace("/", string.Empty);
		var errors = (await session.QueryAsync<TranVulcanHht>($"where DenDay='{ymd}' AND VdCnvDate=0")).Select(r => r.ErrorMsg).ToList();
		session.Check($"{name}:HHT全行が伝票になる", errors.Count == 0, new { hht.Vm.StatusMessage, errors });
	}

	static async Task<List<string>> CommitAsync(VmSession session, string name, string day, params (long Id, int Su)[] targets) {
		session.ClearDialogs();
		var commit = session.OpenView<HaibunCommitView, HaibunCommitViewModel>();
		commit.Input($"{name}:配分確定の条件", vm => { vm.DenDayFromText = vm.DenDayToText = vm.KakuteiDayText = day; vm.SokoCode = "008000"; vm.MaxCountText = "500"; });
		await commit.RunAsync($"{name}:検索", vm => vm.SearchCommand);
		foreach (var (id, su) in targets) {
			var row = commit.Vm.Rows.SingleOrDefault(r => r.Id == id);
			if (!session.Check($"{name}:配分が一覧に出る", row != null)) return [];
			row!.KakuteiSu = su;
			row.IsChecked = true;
			session.Note($"{name}:確定数", new { requested = su, row.KakuteiSu });
		}
		await commit.RunAsync($"{name}:確定", vm => vm.ConfirmSelectedCommand);
		return [.. session.Dialogs.Select(d => d.Request.Message)];
	}

	/// <summary>画像を保存する。既存画面の表示は本シナリオの合否対象外なので、自動検出の結果は件数だけ記録する</summary>
	static async Task CaptureAsync(VmSession session, Window view, string directory, string name) {
		await Application.Current.Dispatcher.InvokeAsync(view.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
		await Task.Delay(300);
		var path = ScreenLayoutCheck.SaveJpeg(view, directory, name);
		session.Note($"{name}:画面画像", new { path, layoutIssues = ScreenLayoutCheck.Inspect(view).Count(x => x.Kind != ScreenLayoutCheck.LongCellKind) });
	}

	// ---------------- 照合 ----------------

	sealed record Qty(int Su, int Reserve, int Transit);

	static string Where(Sku s) => $"Id_Shohin={s.Id_Shohin} AND Id_Col={s.Id_Col} AND Id_Siz={s.Id_Siz}";
	static bool Is(TranHaibun h, Sku s) => h.Id_Shohin == s.Id_Shohin && h.Id_Col == s.Id_Col && h.Id_Siz == s.Id_Siz;

	static async Task<Qty> QtyAsync(VmSession session, long soko, Sku s) {
		var real = await session.QueryAsync<SummaryRealStock>($"where Id_Soko={soko} AND {Where(s)}");
		var month = await session.QueryAsync<SummaryStock>($"where Id_Soko={soko} AND {Where(s)}");
		return new Qty(real.Sum(x => x.Su), real.Sum(x => x.ReserveQty), month.Sum(x => x.TransitQty));
	}

	static async Task<List<SummaryStock>> MonthlyAsync(VmSession session) =>
		await session.QueryAsync<SummaryStock>("where Id_Shohin IN (10055,10063,10076) order by SumMonth, Id_Soko, Id_Shohin, Id_Col, Id_Siz");

	/// <summary>4場所×6SKUの在庫・引当・積送を期待値と照合し、現在庫と月次在庫の一致（J-03）も見る</summary>
	static async Task StockAsync(VmSession session, string phase, int[][] su, int[][]? transit = null, int[]? reserveW = null) {
		var real = await session.QueryAsync<SummaryRealStock>("where Id_Shohin IN (10055,10063,10076)");
		var month = await MonthlyAsync(session);
		var ok = true;
		var table = new List<string>();
		long jodai = 0, gedai = 0;
		for (var p = 0; p < Places.Length; p++) {
			var gotSu = new int[6]; var gotRes = new int[6]; var gotTr = new int[6]; var gotMonth = new int[6];
			for (var i = 0; i < 6; i++) {
				var s = Skus[i];
				var r = real.Where(x => x.Id_Soko == Places[p] && x.Id_Shohin == s.Id_Shohin && x.Id_Col == s.Id_Col && x.Id_Siz == s.Id_Siz).ToList();
				var m = month.Where(x => x.Id_Soko == Places[p] && x.Id_Shohin == s.Id_Shohin && x.Id_Col == s.Id_Col && x.Id_Siz == s.Id_Siz).ToList();
				gotSu[i] = r.Sum(x => x.Su); gotRes[i] = r.Sum(x => x.ReserveQty); gotTr[i] = m.Sum(x => x.TransitQty); gotMonth[i] = m.Sum(x => x.Su);
				jodai += (long)gotSu[i] * s.Jodai; gedai += (long)gotSu[i] * s.Gedai;
			}
			ok &= gotSu.SequenceEqual(su[p]) && gotMonth.SequenceEqual(su[p]) && gotTr.SequenceEqual(transit?[p] ?? new int[6]) && gotRes.SequenceEqual(p == 0 && reserveW != null ? reserveW : new int[6]);
			table.Add($"{PlaceNames[p]} 在庫[{string.Join(",", gotSu)}]={gotSu.Sum()} 月次=[{string.Join(",", gotMonth)}] 引当={gotRes.Sum()} 積送[{string.Join(",", gotTr)}]={gotTr.Sum()}");
		}
		session.Check($"{phase}:在庫・引当・積送が期待値と一致", ok, new { table, jodai, gedai });
	}

	/// <summary>伝票の明細（SKU別数量・金額・上代・下代）とヘッダ合計を照合する</summary>
	static async Task SlipAsync<T0>(VmSession session, string name, long id, int[] qty, long kingaku, long jodai, long gedai) where T0 : TranAllHeader {
		var h = await ByIdAsync<T0>(session, id);
		var m = h.Jmeisai ?? [];
		var got = Skus.Select(s => m.Where(x => x.Id_Shohin == s.Id_Shohin && x.Id_Col == s.Id_Col && x.Id_Siz == s.Id_Siz).Sum(x => x.Su)).ToArray();
		var actual = new { Kingaku = m.Sum(x => x.Kingaku), Jodai = m.Sum(x => (long)x.Su * x.Jodai), Gedai = m.Sum(x => (long)x.Su * x.Gedai), h.SuTotal, h.KingakuTotal, h.JodaiTotal, h.GedaiTotal };
		var ok = got.SequenceEqual(qty) && m.Sum(x => x.Su) == qty.Sum() && actual.Kingaku == kingaku && actual.Jodai == jodai && actual.Gedai == gedai && h.SuTotal == qty.Sum() && h.KingakuTotal == kingaku;
		ok &= h.JodaiTotal == jodai && h.GedaiTotal == gedai;
		session.Check($"{name}:数量・金額・上代・下代", ok, new { id, got, actual, expected = new { kingaku, jodai, gedai } });
	}

	static async Task<T0> ByIdAsync<T0>(VmSession session, long id) => (await session.QueryAsync<T0>($"where Id={id}")).Single();

	static async Task<List<string>> MasterPricesAsync(VmSession session) =>
		[.. (await session.QueryAsync<MasterShohin>("where Id IN (10055,10063,10076) order by Id")).Select(x => $"{x.Id}:{x.TankaJodai}:{x.TankaGenka}")];

	static async Task<List<string>> SnapshotAsync(VmSession session) => [
		.. (await MonthlyAsync(session)).Where(x => (x.Su | x.InQty | x.OutQty | x.TransitQty | x.ReserveQty) != 0)
			.Select(x => $"M:{x.SumMonth}:{x.Id_Soko}:{x.Id_Shohin}:{x.Id_Col}:{x.Id_Siz}:{x.Su}:{x.InQty}:{x.OutQty}:{x.TransitQty}:{x.ReserveQty}"),
		.. (await session.QueryAsync<SummaryRealStock>("where Id_Shohin IN (10055,10063,10076) order by Id_Soko, Id_Shohin, Id_Col, Id_Siz")).Where(x => (x.Su | x.ReserveQty) != 0)
			.Select(x => $"R:{x.Id_Soko}:{x.Id_Shohin}:{x.Id_Col}:{x.Id_Siz}:{x.Su}:{x.ReserveQty}"),
	];

	/// <summary>移動未受リスト（SKU別・未受のみ）が印刷に使うSQLを画面から取り出し、複製DBへ読取専用で実行する</summary>
	static List<Dictionary<string, object?>> Unreceived(string sokoCode, string day) {
		var vm = new IdoUnreceivedListViewModel { DenDayFrom = day, DenDayTo = day, SokoCodeFrom = sokoCode, SokoCodeTo = sokoCode };
		var method = typeof(IdoUnreceivedListViewModel).GetMethod("BuildPrintSqlParamAsync", BindingFlags.Instance | BindingFlags.NonPublic)
			?? throw new InvalidOperationException("BuildPrintSqlParamAsync が見つかりません。");
		var param = ((Task<QueryListSqlParam?>)method.Invoke(vm, [CancellationToken.None])!).Result ?? throw new InvalidOperationException("SQLを作れません。");
		using var connection = Connection(SqliteOpenMode.ReadOnly);
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = param.Sql;
		for (var i = 0; i < param.Parameters.Length; i++) command.Parameters.AddWithValue("@" + i, param.Parameters[i]);
		using var reader = command.ExecuteReader();
		var rows = new List<Dictionary<string, object?>>();
		while (reader.Read()) rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
		return rows;
	}

	// ---------------- データ作成 ----------------

	static CodeNameView View(long id) => new(id, _tokui[id].Code, _tokui[id].Name);

	static Tran99Meisai Line(Sku s, int no, int su, int tanka) => new() {
		No = no, Id_Shohin = s.Id_Shohin, Code_Shohin = s.Code_Shohin, Id_Col = s.Id_Col, Code_Col = s.Code_Col, Id_Siz = s.Id_Siz, Code_Siz = s.Code_Siz, JanCode = s.Jan,
		Su = su, Tanka = tanka, Kingaku = (long)su * tanka, Jodai = s.Jodai, Gedai = s.Gedai, Id_Tax = 1,
	};

	static T0 Fill<T0>(T0 slip, int[] qty, int[] tanka) where T0 : TranAllHeader {
		var lines = Skus.Select((s, i) => (s, i)).Where(x => qty[x.i] != 0).Select((x, n) => Line(x.s, n + 1, qty[x.i], tanka[x.i])).ToList();
		slip.Id_Shain = _shain.Id;
		slip.VShain = new CodeNameView(_shain.Id, _shain.Code, _shain.Name);
		slip.Jmeisai = lines;
		slip.SuTotal = lines.Sum(m => m.Su);
		slip.KingakuTotal = lines.Sum(m => m.Kingaku);
		slip.JodaiTotal = lines.Sum(m => (long)m.Su * m.Jodai);
		slip.GedaiTotal = lines.Sum(m => (long)m.Su * m.Gedai);
		slip.Memo = "UAT storeflow";
		return slip;
	}

	static Tran03Shiire Purchase(string day, long hachuId, IEnumerable<(Sku Sku, int Su, int Tanka)> rows) {
		var lines = rows.Select((r, i) => Line(r.Sku, i + 1, r.Su, r.Tanka)).ToList();
		var tran = new Tran03Shiire {
			DenDay = day, KakeDay = day, Id_Soko = W, VSoko = View(W), RelateNo1 = (int)hachuId, Id_Shiire = _shiire.Id, VShiire = new CodeNameView(_shiire.Id, _shiire.Code, _shiire.Name),
			Id_Shain = _shain.Id, Rate = 100, SuTotal = lines.Sum(m => m.Su), KingakuTotal = lines.Sum(m => m.Kingaku),
			JodaiTotal = lines.Sum(m => (long)m.Su * m.Jodai), GedaiTotal = lines.Sum(m => (long)m.Su * m.Gedai), Jmeisai = lines, Memo = "UAT storeflow",
		};
		tran.EnKubun = EnumShiire.Shiire;
		return tran;
	}

	static TranHaibun Haibun(EnumHaibun kubun, string day, long tenpo, Sku s, int su, int relate) => new() {
		DenDay = day, NouhinDay = day, Id_Soko = W, Id_Tenpo = tenpo, Kubun = (int)kubun, Id_Shohin = s.Id_Shohin, Id_Col = s.Id_Col, Id_Siz = s.Id_Siz, JanCode = s.Jan,
		Su = su, Tanka = s.Jodai, Kingaku = su * s.Jodai, Jodai = s.Jodai, Gedai = s.Gedai, RelateNo1 = relate, Id_Shain = _shain.Id, Memo = "UAT storeflow",
	};

	static TranVulcanHht Hht(int type, string day, long shop, Sku s, int su, int tanka, long to = 0) => new() {
		Type0 = type, HhtNo = 901, Serial = ++_serial, DenDay = day, Shop = _tokui[shop].Code.PadLeft(8, '0'), Tanto = _shain.Code.PadLeft(6, '0'), HanKubun = 0, ComputerName = "UATVM", UserName = "UATVM",
		Jan1 = s.Jan, Su = su, Tanka = tanka, ToriSaki = to > 0 ? _tokui[to].Code.PadLeft(8, '0') : string.Empty,
	};

	static string F(LogisticsCsvLine line, string header) {
		var index = LogisticsFileFormat.ColumnIndex(LogisticsDataKind.ORDER, header);
		return index >= 0 && index < line.Fields.Count ? line.Fields[index] : string.Empty;
	}

	static Encoding Cp932 {
		get {
			if (_cp932 == null) {
				Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
				_cp932 = Encoding.GetEncoding(932);
			}
			return _cp932;
		}
	}

	static SqliteConnection Connection(SqliteOpenMode mode = SqliteOpenMode.ReadWrite) =>
		new(new SqliteConnectionStringBuilder { DataSource = _dbPath, Mode = mode, Pooling = false, DefaultTimeout = 60 }.ToString());

	static void CopyTree(string from, string to) {
		Directory.CreateDirectory(to);
		foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
		foreach (var dir in Directory.GetDirectories(from)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
	}
}
