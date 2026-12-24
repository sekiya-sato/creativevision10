using System;
using System.Collections.Generic;
using System.Linq;
using CvBase;
using CvBase.Share;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.CvServer;

/// <summary>
/// <see cref="TaxCalculator.Apply"/> の共通消費税計算（伝票単位・請求単位・按分・端数処理）。
/// 税率スナップショット・税区分別課税対象額・伝票／請求単位の丸め・端数配賦を固定する。
/// </summary>
[TestClass]
public class TaxCalculatorTests {

	/// <summary>Id_Tax=1 は10%、Id_Tax=2 は8%を返す単純な rateOf</summary>
	static int RateOf(long taxId) => taxId switch {
		1 => 10,
		2 => 8,
		_ => 0,
	};

	static Tran99Meisai Line(int no, long idTax, int kingaku) =>
		new() { No = no, Id_Tax = idTax, Kingaku = kingaku };

	static Tran99MaterialMeisai MaterialLine(int no, long idTax, long kingaku) =>
		new() { No = no, Id_Tax = idTax, Kingaku = kingaku };

	[TestMethod]
	public void Apply_伝票単位_単一税区分は税区分ごとに1回だけ丸める() {
		var meisai = new List<Tran99Meisai> { Line(1, 1, 100), Line(2, 1, 200), Line(3, 1, 300) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(600L, totals.TaxableAmount1);
		Assert.AreEqual(60L, totals.Tax1);
		Assert.AreEqual(0L, totals.Tax2);
		Assert.AreEqual(0L, totals.Tax3);
		Assert.AreEqual(60L, meisai.Sum(m => m.Tax));
	}

	[TestMethod]
	public void Apply_伝票単位_税区分混在は別々に1回ずつ丸める() {
		// Id_Tax=1(10%) と Id_Tax=2(8%) が混在。全件10%一括にすると結果が変わることを確認する
		var meisai = new List<Tran99Meisai> { Line(1, 1, 1000), Line(2, 2, 1000) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(1000L, totals.TaxableAmount1);
		Assert.AreEqual(1000L, totals.TaxableAmount2);
		Assert.AreEqual(100L, totals.Tax1); // 1000 * 10%
		Assert.AreEqual(80L, totals.Tax2);  // 1000 * 8%
		Assert.AreEqual(100, meisai[0].Tax);
		Assert.AreEqual(80, meisai[1].Tax);
	}

	[TestMethod]
	public void Apply_端数処理3通りで結果が変わる() {
		// 105円 * 10% = 10.5円。四捨五入11/切上11/切捨10 になるよう、切上と四捨五入が一致するケースも混ぜて確認する
		var round = TaxCalculator.Apply(
			Cast(Line(1, 1, 105)), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);
		var ceiling = TaxCalculator.Apply(
			Cast(Line(1, 1, 105)), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Ceiling);
		var floor = TaxCalculator.Apply(
			Cast(Line(1, 1, 105)), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Floor);

		Assert.AreEqual(11L, round.Tax1);   // 10.5 → 四捨五入で11
		Assert.AreEqual(11L, ceiling.Tax1); // 10.5 → 切上で11
		Assert.AreEqual(10L, floor.Tax1);   // 10.5 → 切捨で10
	}

	static IEnumerable<ITaxMeisaiLine> Cast(params Tran99Meisai[] lines) => lines.Cast<ITaxMeisaiLine>();

	[TestMethod]
	public void Apply_按分は端数を最終行へ寄せて明細合計をヘッダと必ず一致させる() {
		// 100/200/303 の合計603に10%→60.3→四捨五入60。単純比例配分だと 9+19+30=58 のように合計がずれるケース
		var meisai = new List<Tran99Meisai> { Line(1, 1, 100), Line(2, 1, 200), Line(3, 1, 303) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(60L, totals.Tax1);
		Assert.AreEqual(60, meisai.Sum(m => m.Tax));
		// 端数は課税対象額が最大の行(No.3, 303円)へ寄せる
		var expectedShare2 = 60 * 200 / 603; // = 19
		var expectedShare1 = 60 * 100 / 603; // = 9
		Assert.AreEqual(expectedShare1, meisai[0].Tax);
		Assert.AreEqual(expectedShare2, meisai[1].Tax);
		Assert.AreEqual(60 - expectedShare1 - expectedShare2, meisai[2].Tax);
	}

	[TestMethod]
	public void Apply_請求単位はTaxが0でTaxableAmountのみ確定する() {
		var meisai = new List<Tran99Meisai> { Line(1, 1, 100), Line(2, 1, 200), Line(3, 2, 500) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Billing, EnumRounding.Round);

		Assert.AreEqual(0L, totals.Tax1);
		Assert.AreEqual(0L, totals.Tax2);
		Assert.AreEqual(0L, totals.Tax3);
		Assert.AreEqual(300L, totals.TaxableAmount1);
		Assert.AreEqual(500L, totals.TaxableAmount2);
		Assert.IsTrue(meisai.All(m => m.Tax == 0));
	}

	[TestMethod]
	public void Apply_非課税は課税対象額にも税額にも含まれない() {
		var meisai = new List<Tran99Meisai> { Line(1, 0, 5000), Line(2, 1, 1000) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(1000L, totals.TaxableAmount1);
		Assert.AreEqual(100L, totals.Tax1);
		Assert.AreEqual(0, meisai[0].Tax);
		Assert.AreEqual(0, meisai[0].TaxRate);
	}

	[TestMethod]
	public void Apply_負の明細金額は課税対象額と税額も負になる() {
		var meisai = new List<Tran99Meisai> { Line(1, 1, -1000), Line(2, 1, -2000) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(-3000L, totals.TaxableAmount1);
		Assert.AreEqual(-300L, totals.Tax1);
		Assert.AreEqual(-100L, meisai[0].Tax);
		Assert.AreEqual(-200L, meisai[1].Tax);
	}

	[TestMethod]
	[DataRow(EnumRounding.Round, -11L)]
	[DataRow(EnumRounding.Ceiling, -11L)]
	[DataRow(EnumRounding.Floor, -10L)]
	public void Apply_負の税額は絶対値で丸めて符号を戻す(EnumRounding rounding, long expected) {
		// 同額の＋伝票と−伝票が、どの端数処理でも打ち消し合うこと
		var minus = TaxCalculator.Apply(Cast(Line(1, 1, -105)), RateOf, EnumTaxCalcUnit.Slip, rounding);
		var plus = TaxCalculator.Apply(Cast(Line(1, 1, 105)), RateOf, EnumTaxCalcUnit.Slip, rounding);

		Assert.AreEqual(expected, minus.Tax1);
		Assert.AreEqual(0L, plus.Tax1 + minus.Tax1);
	}

	[TestMethod]
	public void Apply_符号が混ざる明細は差引額に課税し明細税額の合計も一致する() {
		// 10%: 10005-10000=5 → 税1。差引額の比で按分すると明細税額が2001/-2000になるため、明細ごとの税額に端数を寄せる
		var meisai = new List<Tran99Meisai> { Line(1, 1, 10005), Line(2, 1, -10000), Line(3, 2, 300), Line(4, 2, -1300) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(5L, totals.TaxableAmount1);
		Assert.AreEqual(-1000L, totals.TaxableAmount2);
		Assert.AreEqual(1L, totals.Tax1);
		Assert.AreEqual(-80L, totals.Tax2);
		Assert.AreEqual(1001L, meisai[0].Tax);
		Assert.AreEqual(-1000L, meisai[1].Tax);
		Assert.AreEqual(24L, meisai[2].Tax);
		Assert.AreEqual(-104L, meisai[3].Tax);
	}

	[TestMethod]
	public void Apply_符号が混ざる明細の端数は逆符号の明細へ寄せない() {
		// 9円×20行と−10円×1行。差引170円の税17。端数18を最大の−10円の行へ寄せると明細税が＋17になってしまう
		var meisai = Enumerable.Range(1, 20).Select(i => Line(i, 1, 9)).Append(Line(21, 1, -10)).ToList();

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(17L, totals.Tax1);
		Assert.AreEqual(17L, meisai.Sum(m => m.Tax));
		Assert.AreEqual(-1L, meisai[20].Tax);
		Assert.IsTrue(meisai.Take(20).All(m => m.Tax is 0 or 1));
	}

	[TestMethod]
	public void Apply_符号が混ざり合計0なら税額0で明細税額も打ち消し合う() {
		var meisai = new List<Tran99Meisai> { Line(1, 1, 1600), Line(2, 1, -1600) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(0L, totals.TaxableAmount1);
		Assert.AreEqual(0L, totals.Tax1);
		Assert.AreEqual(160L, meisai[0].Tax);
		Assert.AreEqual(-160L, meisai[1].Tax);
	}

	[TestMethod]
	public void Apply_請求単位の負の明細は課税対象額だけ符号付きで確定する() {
		var meisai = new List<Tran99Meisai> { Line(1, 1, -300), Line(2, 1, 100) };

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Billing, EnumRounding.Round);

		Assert.AreEqual(-200L, totals.TaxableAmount1);
		Assert.AreEqual(0L, totals.Tax1);
		Assert.IsTrue(meisai.All(m => m.Tax == 0));
	}

	[TestMethod]
	public void Apply_Tran99MaterialMeisaiでも同じ結果になる() {
		var meisai = new List<Tran99MaterialMeisai> {
			MaterialLine(1, 1, 100), MaterialLine(2, 1, 200), MaterialLine(3, 1, 303),
		};

		var totals = TaxCalculator.Apply(
			meisai.Cast<ITaxMeisaiLine>(), RateOf, EnumTaxCalcUnit.Slip, EnumRounding.Round);

		Assert.AreEqual(60L, totals.Tax1);
		Assert.AreEqual(60L, meisai.Sum(m => m.Tax));
		var expectedShare1 = 60 * 100 / 603;
		var expectedShare2 = 60 * 200 / 603;
		Assert.AreEqual(expectedShare1, meisai[0].Tax);
		Assert.AreEqual(expectedShare2, meisai[1].Tax);
		Assert.AreEqual(60 - expectedShare1 - expectedShare2, meisai[2].Tax);
	}
}
