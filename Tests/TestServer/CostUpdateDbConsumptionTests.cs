using System;
using System.Linq;
using CvBase;
using CvBase.Share;
using CvBaseSqlite;
using CvDomainLogic;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.CvServer;

/// <summary>
/// 消化仕入更新（Step 5）の単体テスト。
/// SQLiteインメモリDBの作成作法は<see cref="CostUpdateDbTests"/>・<see cref="SummaryDbTests"/>に合わせる。
/// </summary>
[TestClass]
public class CostUpdateDbConsumptionTests {
	private ExDatabaseSqlite? _db;
	private SqliteConnection? _anchorConnection;

	[TestInitialize]
	public void Initialize() {
		var databaseName = $"CostUpdateDbConsumptionTests-{Guid.NewGuid():N}";
		var connectionString = new SqliteConnectionStringBuilder {
			DataSource = databaseName,
			Mode = SqliteOpenMode.Memory,
			Cache = SqliteCacheMode.Shared,
		}.ToString();
		_anchorConnection = new SqliteConnection(connectionString);
		_anchorConnection.Open();
		var conn = new SqliteConnection(connectionString);
		conn.Open();
		_db = new ExDatabaseSqlite(conn);
		_db.KeepConnectionAlive = true;
		// 全体排他が
		// ApplyConsumptionPurchasesで使うため、個々のテストのテーブル準備に関わらずここで作っておく。
		_db.CreateTable(typeof(SysSequence), true, false);
		_db.CreateTable(typeof(SysHistAutoexec), true, false);
	}

	[TestCleanup]
	public void Cleanup() {
		_db?.Close();
		(_db?.Connection as SqliteConnection)?.Close();
		_anchorConnection?.Close();
	}

	private ExDatabaseSqlite Db => _db ?? throw new AssertFailedException("Database not initialized");

	// ------------------------------------------------------------------
	// テーブル・データ準備
	// ------------------------------------------------------------------

	private void CreateConsumptionTables() {
		Db.CreateTable(typeof(MasterSysman), true, false);
		Db.CreateTable(typeof(MasterShohin), true, false);
		Db.CreateTable(typeof(MasterShain), true, false);
		Db.CreateTable(typeof(MasterShiire), true, false);
		Db.CreateTable(typeof(MasterMeisho), true, false);
		// CreateSummaryStockSql/CreateRealStockSqlがLEFT JOINで参照するため必要(在庫集計のIsZaiko判定)
		Db.CreateTable(typeof(MasterTokui), true, false);
		Db.CreateTable(typeof(Tran00Uriage), true, false);
		Db.CreateTable(typeof(Tran01Tenuri), true, false);
		Db.CreateTable(typeof(Tran03Shiire), true, false);
		Db.CreateTable(typeof(Tran02Material), true, false);
		Db.CreateTable(typeof(Tran07Shiharai), true, false);
		Db.CreateTable(typeof(SummaryKaiKake), true, false);
		Db.CreateTable(typeof(SummaryKaiShi), true, false);
		Db.CreateTable(typeof(SummaryStock), true, false);
		Db.CreateTable(typeof(SummaryRealStock), true, false);
		Db.CreateTable(typeof(TranConsumptionPurchaseLink), true, false);
		Db.CreateTable(typeof(TranGenka), true, false);
		Db.Execute($"CREATE UNIQUE INDEX TranGenka_uk1 ON {nameof(TranGenka)} (SumMonth, Id_Shohin, CostMethod, ChangeKind)");
		// CreateTableはKeyDmlの一意索引を作らないため、ON CONFLICTが参照する一意キーを明示的に作る(SummaryDbTests.PrepareStockTablesと同じ作法)
		Db.Execute("CREATE UNIQUE INDEX SummaryStock_unq1 ON SummaryStock (SumMonth, Id_Soko, Id_Shohin, Id_Col, Id_Siz)");
		Db.Execute("CREATE UNIQUE INDEX SummaryRealStock_unq1 ON SummaryRealStock (Id_Soko, Id_Shohin, Id_Col, Id_Siz)");
		// 末日締めにして対象月=暦月にする(テストの期間計算を単純にするため)
		Db.Insert(new MasterSysman { ShimeBi = 99, CostMethod = 0, Vdc = 1, Vdu = 1 });
	}

	private long InsertConsumptionShohin(
		string code, long idConsignmentShiire, EnumConsumptionCalcType calcType,
		int rateBp = 0, int roundingUnit = 1, EnumRounding rounding = EnumRounding.Round,
		int tankaShiire = 0, int tankaGenka = 0, long idTax = 1) {
		var shohin = new MasterShohin {
			Code = code,
			Name = $"商品{code}",
			IsZaiko = 1,
			PurchaseType = (int)EnumPurchaseType.Consumption,
			Id_ConsignmentShiire = idConsignmentShiire,
			ConsumptionCalcType = (int)calcType,
			ConsumptionRateBasisPoints = rateBp,
			ConsumptionRoundingUnit = roundingUnit,
			ConsumptionRounding = (int)rounding,
			TankaShiire = tankaShiire,
			TankaGenka = tankaGenka,
			Id_Tax = idTax,
			Vdc = 1,
			Vdu = 1,
		};
		Db.Insert(shohin);
		return shohin.Id;
	}

	private long InsertNormalShohin(string code) {
		var shohin = new MasterShohin { Code = code, Name = $"商品{code}", IsZaiko = 1, PurchaseType = (int)EnumPurchaseType.Normal, Vdc = 1, Vdu = 1 };
		Db.Insert(shohin);
		return shohin.Id;
	}

	private long InsertShiire(string code) {
		var shiire = new MasterShiire { Code = code, Name = $"仕入先{code}", Vdc = 1, Vdu = 1 };
		Db.Insert(shiire);
		return shiire.Id;
	}

	private long InsertShain(string code) {
		var shain = new MasterShain { Code = code, Name = $"社員{code}", Vdc = 1, Vdu = 1 };
		Db.Insert(shain);
		return shain.Id;
	}

	private long InsertUriage(string denDay, int kubun, long idSoko, params Tran99Meisai[] meisai) {
		var header = new Tran00Uriage { DenDay = denDay, KakeDay = denDay, Id_Soko = idSoko, Jmeisai = [.. meisai], Vdc = 1, Vdu = 1 };
		header.Kubun = kubun;
		Db.Insert(header);
		return header.Id;
	}

	/// <summary>店舗売上(<see cref="Tran01Tenuri"/>)を1件登録する。卸売上(<see cref="Tran00Uriage"/>)と同じく
	/// <see cref="ProcessSalesTable"/>の対象テーブルであることを確認するために使う。</summary>
	private long InsertTenuri(string denDay, int kubun, long idSoko, params Tran99Meisai[] meisai) {
		var header = new Tran01Tenuri { DenDay = denDay, Id_Soko = idSoko, Jmeisai = [.. meisai], Vdc = 1, Vdu = 1 };
		header.Kubun = kubun;
		Db.Insert(header);
		return header.Id;
	}

	private static Tran99Meisai NewLine(int no, long idShohin, int su, int tanka, int jodai = 0) => new() {
		No = no,
		Id_Shohin = idShohin,
		Su = su,
		Tanka = tanka,
		Jodai = jodai,
		Kingaku = (long)su * tanka,
	};

	private static CostUpdateParameter NewParam(string targetMonth, long idShain, string batchId = "batch-1") => new() {
		TargetMonth = targetMonth,
		ProcessKind = EnumCostProcessKind.ConsumptionPurchase,
		Id_Shain = idShain,
		BatchId = batchId,
	};

	// ------------------------------------------------------------------
	// 作業A回帰: 在庫除外・買掛計上( T-03)
	// ------------------------------------------------------------------

	[TestMethod]
	public void Apply_GeneratesPurchase_ExcludedFromStock_IncludedInKaiKake() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var result = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual(0, generated[0].IsStock);
		Assert.AreEqual(3, generated[0].Jmeisai![0].Su);
		Assert.AreEqual(500, generated[0].Jmeisai![0].Tanka);

		// 在庫は増減しない(作業A: CreateSummaryStockSql/CreateRealStockSqlのIsStock=1条件)
		new SummaryDb(Db).CalcTran2SummaryStock(nameof(Tran03Shiire), "Id_Soko", generated[0].Id, false);
		Assert.AreEqual(0, Db.Fetch<SummaryStock>("WHERE Id_Shohin=@0", idShohin).Count);
		Assert.AreEqual(0, Db.Fetch<SummaryRealStock>("WHERE Id_Shohin=@0", idShohin).Count);

		// 買掛には積まれる(IsStock=0でもIsPayを条件にする既存の買掛集計は素通しする)
		var kaikake = Db.Fetch<SummaryKaiKake>("WHERE Id_Shiire=@0", idShiire);
		Assert.AreEqual(1, kaikake.Count);
		Assert.AreEqual(1500, kaikake[0].Shiire);
	}

	// ------------------------------------------------------------------
	// 計算区分0/1
	// ------------------------------------------------------------------

	[TestMethod]
	public void Preview_CalcTypeCostBased_UsesTankaShiireWhenPositive() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 700, tankaGenka: 300);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreEqual(EnumCostCalcError.None, rows[0].Error);
		Assert.AreEqual(700, rows[0].UnitCost);
	}

	[TestMethod]
	public void Preview_CalcTypeCostBased_FallsBackToResolveCostAsOf_ThenTankaGenka() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 0, tankaGenka: 300);
		var idShain = InsertShain("E1");
		// 履歴が無い場合はTankaGenkaへフォールバックする
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreEqual(300, rows[0].UnitCost);

		// TranGenkaに履歴があればそちらを優先する
		Db.Insert(new TranGenka {
			BatchId = "b", SumMonth = "202608", EffectiveDay = "20260820",
			CostMethod = (int)EnumCostMethod.Fixed, ChangeKind = 0, Id_Shohin = idShohin, AfterCost = 555, Vdc = 1, Vdu = 1,
		});
		var rows2 = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;
		Assert.AreEqual(555, rows2[0].UnitCost);
	}

	[TestMethod]
	public void Preview_CalcTypeRateBased_MatchesCostCalculator() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.RateBased, rateBp: 6500, roundingUnit: 10, rounding: EnumRounding.Floor);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1999));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		var expected = CostCalculator.CalcConsumptionUnitCostByRate(1999, 6500, 10, EnumRounding.Floor);
		Assert.AreEqual(1, rows.Count);
		Assert.AreEqual(expected.AfterCost, rows[0].UnitCost);
	}

	// ------------------------------------------------------------------
	// 生成単位
	// ------------------------------------------------------------------

	[TestMethod]
	public void Apply_SameHeaderDifferentConsignmentShiire_SplitsIntoSeparateGeneratedPurchases() {
		CreateConsumptionTables();
		var idShiire1 = InsertShiire("SR1");
		var idShiire2 = InsertShiire("SR2");
		var idShohin1 = InsertConsumptionShohin("C1", idShiire1, EnumConsumptionCalcType.CostBased, tankaShiire: 100);
		var idShohin2 = InsertConsumptionShohin("C2", idShiire2, EnumConsumptionCalcType.CostBased, tankaShiire: 200);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin1, su: 1, tanka: 1000), NewLine(2, idShohin2, su: 1, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		Assert.AreEqual(2, result.UpdatedCount);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(2, generated.Count);
	}

	[TestMethod]
	public void Apply_PositiveAndNegativeKubun_ProducesSeparateHeadersWithExpectedSign() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 100);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000)); // 売上→仕入生成
		InsertUriage("20260911", 20, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000)); // 返品→仕入返品生成

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(2, generated.Count);
		Assert.IsTrue(generated.Any(g => g.Kubun == (int)EnumShiire.SoldOnShiire && g.CalcFlag == 1));
		Assert.IsTrue(generated.Any(g => g.Kubun == (int)EnumShiire.SoldOnHenpin && g.CalcFlag == -1));
	}

	[TestMethod]
	public void Apply_TenuriSource_GeneratesPurchase_SameAsUriage() {
		// C-05: 卸売上(Tran00Uriage)だけでなく店舗売上(Tran01Tenuri)も
		// ProcessSalesTableの対象であることを確認する(既存テストはTran00Uriageしか使っていなかった)。
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertTenuri("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual(2, generated[0].Jmeisai![0].Su);
		Assert.AreEqual(500, generated[0].Jmeisai![0].Tanka);
	}

	[TestMethod]
	public void Apply_UriageAndTenuriBothInPeriod_EachSourceHeaderGeneratesItsOwnPurchase() {
		// 生成単位は(SourceType, SourceId(=売上伝票そのもの), Id_ConsignmentShiire)であり、
		// 卸売上と店舗売上は別のSourceTypeのため、同一商品・同一消化仕入先でもマージされず
		// 伝票ごとに別々の消化仕入が生成される。
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));
		InsertTenuri("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(2, generated.Count);
		Assert.IsTrue(generated.Any(g => g.Jmeisai![0].Su == 2)); // 卸売上分
		Assert.IsTrue(generated.Any(g => g.Jmeisai![0].Su == 3)); // 店舗売上分
	}

	// ------------------------------------------------------------------
	// 再実行
	// ------------------------------------------------------------------

	[TestMethod]
	public void Apply_RunTwiceWithoutChange_IsIdempotent() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var first = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));
		Assert.IsTrue(first.IsSuccess, first.Message);
		var second = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));
		Assert.IsTrue(second.IsSuccess, second.Message);

		Assert.AreEqual(1, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);
		Assert.AreEqual(1, Db.Fetch<TranConsumptionPurchaseLink>("").Count);
	}

	[TestMethod]
	public void Apply_SourceSalesModified_RegeneratesWithNewContent() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		var uriageId = InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		// 元売上の数量を変更してVduを進める
		var uriage = Db.Single<Tran00Uriage>("WHERE Id=@0", uriageId);
		uriage.Jmeisai![0].Su = 9;
		uriage.Vdu += 1;
		Db.Update(uriage);

		var result = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain, "batch-2"));
		Assert.IsTrue(result.IsSuccess, result.Message);

		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual(9, generated[0].Jmeisai![0].Su);
	}

	[TestMethod]
	public void Apply_SourceSalesDeleted_RemovesOldGeneratedPurchase() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		var uriageId = InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));
		Assert.AreEqual(1, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);

		Db.Delete<Tran00Uriage>("WHERE Id=@0", uriageId);
		var result = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain, "batch-2"));

		Assert.IsTrue(result.IsSuccess, result.Message);
		Assert.AreEqual(0, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);
		Assert.AreEqual(0, Db.Fetch<TranConsumptionPurchaseLink>("").Count);
	}

	// ------------------------------------------------------------------
	// 支払計算済みの中断
	// ------------------------------------------------------------------

	[TestMethod]
	public void Apply_PeriodAlreadyPaid_ThrowsAndChangesNothing() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));
		// 対象期間(202609、末日締め=20260901-20260930)と重なる支払計算済み範囲を用意する
		Db.Insert(new SummaryKaiShi { Id_Shiire = idShiire, DenDay = "20260930", DayFrom = "20260901", DayTo = "20260930", Vdc = 1, Vdu = 1 });

		var costUpdateDb = new CostUpdateDb(Db);
		Assert.ThrowsExactly<ConsumptionPurchasePaidPeriodException>(() => costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain)));

		Assert.AreEqual(0, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);
		Assert.AreEqual(0, Db.Fetch<TranConsumptionPurchaseLink>("").Count);

		// 業務チェックによる中断のため排他行は解放され、結果コード2の履歴が残る(2026-11-05変更)
		Assert.AreEqual(0, Db.Fetch<SysSequence>($"WHERE SysSeqType={(int)EmSysSeqType.ManualLock}").Count);
		var history = Db.Fetch<SysHistAutoexec>("").Single();
		Assert.AreEqual(ManualLockDb.BusinessStopReturnCode, history.ReturnCode);
		StringAssert.Contains(history.Memo, ManualLockDb.BusinessStopMarker);
		// 排他が残らないため、再実行しても排他失敗ではなく同じ業務チェックで止まる
		Assert.ThrowsExactly<ConsumptionPurchasePaidPeriodException>(() => costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain)));
	}

	// ------------------------------------------------------------------
	// エラー時は全件ロールバック(-2、)
	// ------------------------------------------------------------------

	[TestMethod]
	public void Apply_AnyErrorRow_ChangesNothing() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var okShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		// 消化仕入先が未設定の不正な商品
		var badShohin = InsertConsumptionShohin("C2", idConsignmentShiire: 0, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, okShohin, su: 1, tanka: 1000));
		InsertUriage("20260911", 10, idSoko: 1, NewLine(1, badShohin, su: 1, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsFalse(result.IsSuccess);
		Assert.AreEqual(1, result.ErrorCount);
		Assert.AreEqual(0, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);
		Assert.AreEqual(0, Db.Fetch<TranConsumptionPurchaseLink>("").Count);
	}

	// ------------------------------------------------------------------
	//  エラー条件
	// ------------------------------------------------------------------

	[TestMethod]
	public void Preview_ConsignmentShiireNotSet_IsError() {
		CreateConsumptionTables();
		var idShohin = InsertConsumptionShohin("C1", idConsignmentShiire: 0, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreNotEqual(string.Empty, rows[0].ErrorMessage);
	}

	[TestMethod]
	public void Preview_RateOutOfRange_IsInvalidRateError() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.RateBased, rateBp: 0);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreEqual(EnumCostCalcError.InvalidRate, rows[0].Error);
	}

	[TestMethod]
	public void Preview_ZeroQuantity_IsError() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 0, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreNotEqual(string.Empty, rows[0].ErrorMessage);
	}

	/// <summary>−数量の売上・返品は符号どおり消化仕入へ計上する。店舗売上と＋−混在の伝票も同じ。</summary>
	[TestMethod]
	[DataRow(false, 10, -3, 0, -1500L, -150L, -1500L, DisplayName = "出荷売上の−")]
	[DataRow(true, 10, -3, 0, -1500L, -150L, -1500L, DisplayName = "店舗売上の−")]
	[DataRow(false, 20, -3, 0, -1500L, -150L, 1500L, DisplayName = "返品の−は返品の取消")]
	[DataRow(false, 10, 5, -2, 1500L, 150L, 1500L, DisplayName = "＋−混在は差引")]
	public void Apply_NegativeQuantity_IsPostedWithSign(
		bool isTenuri, int kubun, int su1, int su2, long expectedKingaku, long expectedTax, long expectedKaiKakeNet) {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var shiire = Db.Single<MasterShiire>("WHERE Id=@0", idShiire);
		shiire.TaxCalcUnit = (int)EnumTaxCalcUnit.Slip;
		Db.Update(shiire);
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		Tran99Meisai[] lines = su2 == 0
			? [NewLine(1, idShohin, su1, tanka: 1000)]
			: [NewLine(1, idShohin, su1, tanka: 1000), NewLine(2, idShohin, su2, tanka: 1000)];
		_ = isTenuri
			? InsertTenuri("20260910", kubun, idSoko: 1, lines)
			: InsertUriage("20260910", kubun, idSoko: 1, lines);
		// 2回実行しても二重に計上しない
		var costUpdateDb = new CostUpdateDb(Db);
		Assert.IsTrue(costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain)).IsSuccess);
		var result = costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain, "batch-2"));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual((int)(kubun == 10 ? EnumShiire.SoldOnShiire : EnumShiire.SoldOnHenpin), generated[0].Kubun);
		Assert.AreEqual(su1 + su2, generated[0].SuTotal);
		Assert.AreEqual(expectedKingaku, generated[0].KingakuTotal);
		Assert.AreEqual(expectedKingaku, generated[0].TaxableAmount1);
		Assert.AreEqual(expectedTax, generated[0].Tax1);
		Assert.AreEqual(expectedKingaku + expectedTax, generated[0].Total);

		var kaikake = Db.Fetch<SummaryKaiKake>("WHERE Id_Shiire=@0", idShiire);
		Assert.AreEqual(1, kaikake.Count);
		Assert.AreEqual(expectedKaiKakeNet, kaikake[0].Shiire - kaikake[0].Henpin);

		Assert.AreEqual(EnumCostProcessStatus.Completed,
			costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase).Status);
	}

	[TestMethod]
	public void Preview_ShohinIdZero_IsErrorWhenHeaderHasConsumptionLine() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		// 商品ID=0の壊れた行を、消化仕入商品の行と同じヘッダに混在させる
		InsertUriage("20260910", 10, idSoko: 1,
			NewLine(1, idShohin, su: 1, tanka: 1000),
			new Tran99Meisai { No = 2, Id_Shohin = 0, Su = 1, Tanka = 100, Kingaku = 100 });

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(2, rows.Count);
		Assert.IsTrue(rows.Any(r => r.SourceLineNo == 2 && !string.IsNullOrEmpty(r.ErrorMessage)));
	}

	[TestMethod]
	public void Preview_InvalidJson_IsError() {
		CreateConsumptionTables();
		var idShain = InsertShain("E1");
		Db.Execute($"INSERT INTO {nameof(Tran00Uriage)} (DenDay, Kubun, Jmeisai, Vdc, Vdu) VALUES (@0, @1, @2, 1, 1)",
			"20260910", 10, "not-json");

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreNotEqual(string.Empty, rows[0].ErrorMessage);
	}

	[TestMethod]
	public void Preview_NormalProductLine_IsIgnoredNotError() {
		CreateConsumptionTables();
		var idNormalShohin = InsertNormalShohin("N1");
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idNormalShohin, su: 1, tanka: 1000));

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(0, rows.Count);
	}

	[TestMethod]
	public void Preview_DiscountKubunWithConsumptionProduct_IsError() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 30, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000)); // Kubun=30 値引

		var rows = new CostUpdateDb(Db).PreviewConsumptionPurchases(NewParam("202609", idShain)).Rows;

		Assert.AreEqual(1, rows.Count);
		Assert.AreNotEqual(string.Empty, rows[0].ErrorMessage);
	}

	// ------------------------------------------------------------------
	// 月次状態(B-7)
	// ------------------------------------------------------------------

	[TestMethod]
	public void FetchCostMonthStatus_Consumption_NoLinks_ReturnsNotRun() {
		CreateConsumptionTables();
		var status = new CostUpdateDb(Db).FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase);
		Assert.AreEqual(EnumCostProcessStatus.NotRun, status.Status);
	}

	[TestMethod]
	public void FetchCostMonthStatus_Consumption_AfterApply_ReturnsCompleted() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		var status = costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase);

		Assert.AreEqual(EnumCostProcessStatus.Completed, status.Status);
	}

	[TestMethod]
	public void FetchCostMonthStatus_Consumption_NewSalesAdded_ReturnsRerunRequired() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		InsertUriage("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));

		var status = costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase);
		Assert.AreEqual(EnumCostProcessStatus.RerunRequired, status.Status);
	}

	[TestMethod]
	public void FetchCostMonthStatus_Consumption_SourceSalesDeleted_ReturnsRerunRequired() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		var uriageId = InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		Db.Delete<Tran00Uriage>("WHERE Id=@0", uriageId);

		var status = costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase);
		Assert.AreEqual(EnumCostProcessStatus.RerunRequired, status.Status);
	}

	[TestMethod]
	public void FetchCostMonthStatus_Consumption_SourceSalesUpdated_ReturnsRerunRequired() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		var uriageId = InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));

		var uriage = Db.Single<Tran00Uriage>("WHERE Id=@0", uriageId);
		uriage.Vdu += 1;
		Db.Update(uriage);

		var status = costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.ConsumptionPurchase);
		Assert.AreEqual(EnumCostProcessStatus.RerunRequired, status.Status);
	}

	// ------------------------------------------------------------------
	// 原価更新への無効化連鎖(手順3、)
	// ------------------------------------------------------------------

	[TestMethod]
	public void FetchCostMonthStatus_CostUpdate_ConsumptionRerunRequired_AlsoBecomesRerunRequired() {
		CreateConsumptionTables();
		Db.CreateTable(typeof(SummaryStock), true, false);
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var costUpdateDb = new CostUpdateDb(Db);
		costUpdateDb.ApplyConsumptionPurchases(NewParam("202609", idShain));
		// 原価更新側にも成果行を作り、それ単体では完了扱いになる状態にしておく
		Db.Insert(new TranGenka {
			BatchId = "b", SumMonth = "202609", EffectiveDay = "20260920",
			CostMethod = 0, ChangeKind = 0, Id_Shohin = idShohin, AfterCost = 500, Vdc = 1, Vdu = 999999,
		});

		// 消化仕入対象売上を後から追加し、消化仕入側を再実行要にする
		InsertUriage("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));

		var status = costUpdateDb.FetchCostMonthStatus("202609", EnumCostProcessKind.CostUpdate);
		Assert.AreEqual(EnumCostProcessStatus.RerunRequired, status.Status);
	}

	// ------------------------------------------------------------------
	// 税: TaxCalculator.Applyは生成単位(ヘッダ1件)ごとに1回だけ呼ぶ
	// ------------------------------------------------------------------

	/// <summary>
	/// 指定した消費税区分の税率(%)をMasterSysman.Jsubへ設定する。<c>DateFrom</c>は空文字にして、
	/// <see cref="TaxRateResolver"/>が新税率(<c>TaxNewRate</c>、既定0)へ読み替える判定
	/// (DateFromの既定値"19010101"は妥当な日付のため、素で設定すると常に新税率側に倒れてしまう)を避ける。
	/// <see cref="HhtProcessUpdateTests"/>が使っているのと同じ回避策。
	/// </summary>
	private void SetTaxRates(params (long idTax, int ratePercent)[] rates) {
		var sysman = Db.Single<MasterSysman>("where Id=1");
		sysman.Jsub = [.. rates.Select(r => new MasterSysTax { Id = r.idTax, TaxRate = r.ratePercent, DateFrom = string.Empty })];
		Db.Update(sysman);
	}

	[TestMethod]
	public void Apply_SlipTaxUnit_HeaderRounding_DiffersFromPerLineRounding() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		// 仕入先マスタを伝票単位( EnumTaxCalcUnit.Slip)にする
		var shiire = Db.Single<MasterShiire>("WHERE Id=@0", idShiire);
		shiire.TaxCalcUnit = (int)EnumTaxCalcUnit.Slip;
		Db.Update(shiire);
		// Id_Taxは既定(1)。MasterSysman.Jsubを設定していないためTaxRateResolverはDefaultTaxRatePercent=10%を返す
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 105);
		var idShain = InsertShain("E1");
		// 同一の生成単位(同一売上ヘッダ・同一仕入先・同一倉庫・同一正負)に落ちる明細を2行用意する。
		// 105円は10%課税でちょうど10.5円になり、四捨五入の境界(端数=50/100)にちょうど乗る値である。
		// 明細ごとに丸めると 105*10%→10.5→四捨五入で11円 が2回発生し、合計は22円になる。
		// 一方、TaxCalculator.Applyは伝票単位でヘッダ1件分の明細をまとめてから1回だけ丸めるため、
		// 210*10%=21.0(端数なし)がそのまま21円になる。21(伝票単位)と22(明細ごとの合計)が一致しない
		// ことを狙って105円を選んでいる。もし実装が退行して明細ごとにApplyを呼ぶようになると、
		// このテストはTax1=22を観測して失敗する。
		InsertUriage("20260910", 10, idSoko: 1,
			NewLine(1, idShohin, su: 1, tanka: 1000),
			NewLine(2, idShohin, su: 1, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual(210L, generated[0].TaxableAmount1);
		// 手計算した定数でアサートする(TaxCalculator.Applyを呼んで期待値を得ると退行を検出できないため)
		Assert.AreEqual(21L, generated[0].Tax1);
	}

	[TestMethod]
	public void Apply_MixedTaxCategories_AggregatesTaxableAmountAndTaxPerCategory() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var shiire = Db.Single<MasterShiire>("WHERE Id=@0", idShiire);
		shiire.TaxCalcUnit = (int)EnumTaxCalcUnit.Slip;
		Db.Update(shiire);
		// Id_Tax=1→10%、Id_Tax=2→8%。既定のDefaultTaxRatePercent(10%)に両方が倒れないよう明示的に分ける
		SetTaxRates((1, 10), (2, 8));
		var idShohin1 = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 1000, idTax: 1);
		var idShohin2 = InsertConsumptionShohin("C2", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500, idTax: 2);
		var idShain = InsertShain("E1");
		// 同一仕入先・同一ヘッダに税区分1と2の商品を混在させ、同一生成単位へ落とす
		InsertUriage("20260910", 10, idSoko: 1,
			NewLine(1, idShohin1, su: 1, tanka: 1000),
			NewLine(2, idShohin2, su: 1, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual(1000L, generated[0].TaxableAmount1);
		Assert.AreEqual(500L, generated[0].TaxableAmount2);
		Assert.AreEqual(0L, generated[0].TaxableAmount3);
		Assert.AreEqual(100L, generated[0].Tax1); // 1000 * 10%
		Assert.AreEqual(40L, generated[0].Tax2);  // 500 * 8%
		Assert.AreEqual(0L, generated[0].Tax3);
	}

	[TestMethod]
	public void Apply_PurchaseReturn_KeepsTaxPositiveWithNegativeHeaderCalcFlag() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var shiire = Db.Single<MasterShiire>("WHERE Id=@0", idShiire);
		shiire.TaxCalcUnit = (int)EnumTaxCalcUnit.Slip;
		Db.Update(shiire);
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 100);
		var idShain = InsertShain("E1");
		// Kubun=20(仕入返品)。数量は正値のまま保持し、正負はヘッダCalcFlagで表現する(末尾)
		InsertUriage("20260910", 20, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual((int)EnumShiire.SoldOnHenpin, generated[0].Kubun);
		Assert.AreEqual(-1, generated[0].CalcFlag);
		// 課税対象額・税額は符号を持たず正値のまま保持する。符号はヘッダCalcFlagだけで表現する
		Assert.AreEqual(100L, generated[0].TaxableAmount1);
		Assert.AreEqual(10L, generated[0].Tax1); // 100 * 10%
	}

	[TestMethod]
	public void Apply_BillingTaxUnit_LeavesTaxZero_AccumulatesTaxableAmountOnly() {
		CreateConsumptionTables();
		// TaxCalcUnitは既定のEnumTaxCalcUnit.Billing(0)のまま変更しない
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 1000);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 2, tanka: 1000));

		var result = new CostUpdateDb(Db).ApplyConsumptionPurchases(NewParam("202609", idShain));

		Assert.IsTrue(result.IsSuccess, result.Message);
		var generated = Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase);
		Assert.AreEqual(1, generated.Count);
		Assert.AreEqual((int)EnumTaxCalcUnit.Billing, generated[0].TaxCalcUnit);
		// 請求単位: 税額は請求/支払計算側で確定するため0のまま(CvBase/TaxCalculator.cs:124のBilling分岐)
		Assert.AreEqual(0L, generated[0].Tax1);
		Assert.AreEqual(0L, generated[0].Tax2);
		Assert.AreEqual(0L, generated[0].Tax3);
		Assert.AreEqual(2000L, generated[0].TaxableAmount1);
	}

	// ------------------------------------------------------------------
	// 確認後の変更検知(-4、2026-09-06追記でStep 9として4処理へ統一)
	// ------------------------------------------------------------------

	[TestMethod]
	public void ApplyConsumptionPurchases_ConfirmedMatches_Succeeds() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		var preview = costUpdateDb.PreviewConsumptionPurchases(previewParam);
		previewParam.Confirmed = preview.Confirmed;

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam);

		Assert.IsTrue(result.IsSuccess, result.Message);
	}

	[TestMethod]
	public void ApplyConsumptionPurchases_ConfirmedOmitted_SkipsCheck() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		costUpdateDb.PreviewConsumptionPurchases(previewParam);
		InsertUriage("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000)); // 確認後にデータ追加

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam); // Confirmedを渡していない

		Assert.IsTrue(result.IsSuccess, result.Message);
	}

	[TestMethod]
	public void ApplyConsumptionPurchases_SourceRowAddedAfterConfirm_Aborts() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		var preview = costUpdateDb.PreviewConsumptionPurchases(previewParam);
		previewParam.Confirmed = preview.Confirmed;

		// 確認後に対象期間の売上を1件追加する
		InsertUriage("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam);

		Assert.IsFalse(result.IsSuccess);
		StringAssert.Contains(result.Message, "確認後にデータが追加・変更・削除されました");
		Assert.AreEqual(0, Db.Fetch<Tran03Shiire>("WHERE GeneratedKind=@0", (int)EnumGeneratedKind.ConsumptionPurchase).Count);
	}

	[TestMethod]
	public void ApplyConsumptionPurchases_SourceRowDeletedAfterConfirm_DetectedByCountEvenWithoutVduAdvance() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		var id1 = InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		var id2 = InsertUriage("20260911", 10, idSoko: 1, NewLine(1, idShohin, su: 1, tanka: 1000));
		// 明示的にVduをずらす(既定のInsertUriageは両方Vdu=1のため、削除対象を「最大Vduではない側」にする)
		var header1 = Db.FirstOrDefault<Tran00Uriage>("WHERE Id=@0", id1)!;
		header1.Vdu = 100;
		Db.Update(header1, ["Vdu"]);
		var header2 = Db.FirstOrDefault<Tran00Uriage>("WHERE Id=@0", id2)!;
		header2.Vdu = 200;
		Db.Update(header2, ["Vdu"]);

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		var preview = costUpdateDb.PreviewConsumptionPurchases(previewParam);
		Assert.AreEqual(200, preview.Confirmed.SourceMaxVdu);
		Assert.AreEqual(2, preview.Confirmed.SourceCount);
		previewParam.Confirmed = preview.Confirmed;

		// 最大Vduを持つ行(id2)ではなく、id1(Vdu=100)だけを削除する。削除後の最大Vduは200のままで前進しない
		Db.Delete<Tran00Uriage>("WHERE Id=@0", id1);

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam);

		Assert.IsFalse(result.IsSuccess);
		StringAssert.Contains(result.Message, "確認後にデータが追加・変更・削除されました");
	}

	[TestMethod]
	public void ApplyConsumptionPurchases_ShimeBiChangedAfterConfirm_Aborts() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		var preview = costUpdateDb.PreviewConsumptionPurchases(previewParam);
		previewParam.Confirmed = preview.Confirmed;

		var sysman = Db.FirstOrDefault<MasterSysman>("WHERE Id=@0", 1L)!;
		sysman.ShimeBi = 20;
		Db.Update(sysman, ["ShimeBi"]);

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam);

		Assert.IsFalse(result.IsSuccess);
		StringAssert.Contains(result.Message, "確認後に自社締日が変更されました");
	}

	[TestMethod]
	public void ApplyConsumptionPurchases_CostMethodChangedAfterConfirm_Aborts() {
		CreateConsumptionTables();
		var idShiire = InsertShiire("SR1");
		var idShohin = InsertConsumptionShohin("C1", idShiire, EnumConsumptionCalcType.CostBased, tankaShiire: 500);
		var idShain = InsertShain("E1");
		InsertUriage("20260910", 10, idSoko: 1, NewLine(1, idShohin, su: 3, tanka: 1000));

		var costUpdateDb = new CostUpdateDb(Db);
		var previewParam = NewParam("202609", idShain);
		var preview = costUpdateDb.PreviewConsumptionPurchases(previewParam);
		previewParam.Confirmed = preview.Confirmed;

		var sysman = Db.FirstOrDefault<MasterSysman>("WHERE Id=@0", 1L)!;
		sysman.CostMethod = (int)EnumCostMethod.TotalAverage;
		Db.Update(sysman, ["CostMethod"]);

		var result = costUpdateDb.ApplyConsumptionPurchases(previewParam);

		Assert.IsFalse(result.IsSuccess);
		StringAssert.Contains(result.Message, "確認後に原価方式が変更されました");
	}
}
