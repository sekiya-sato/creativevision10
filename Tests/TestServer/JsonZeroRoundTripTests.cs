using System;
using CvAsset;
using CvBase;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.CvServer;

/// <summary>
/// 初期値が1で、画面から0を選べる項目が、gRPC のJSON往復と複製で1へ戻らないこと。
/// 共通JSON設定は型の既定値(0)を省くため、項目ごとに0の出力を指定していないと受け側の初期値1になる。
/// </summary>
[TestClass]
public class JsonZeroRoundTripTests {
	[TestMethod]
	public void 商品マスタの非課税と在庫管理しないが保たれる() => Check(new MasterShohin { Id_Tax = 0, IsZaiko = 0 }, x => (x.Id_Tax, x.IsZaiko), (0L, 0));

	[TestMethod]
	public void 得意先マスタの在庫管理しないが保たれる() => Check(new MasterTokui { IsZaiko = 0 }, x => x.IsZaiko, 0);

	[TestMethod]
	public void 生地付属マスタの非課税が保たれる() => Check(new MasterMaterial { Id_Tax = 0 }, x => x.Id_Tax, 0L);

	[TestMethod]
	public void 生地付属仕入の掛計上しないが保たれる() => Check(new Tran02Material { IsPay = 0 }, x => x.IsPay, 0);

	[TestMethod]
	public void 項目のない古いJSONは初期値1で読む() {
		var shohin = Common.DeserializeObject<MasterShohin>("{}")!;
		Assert.AreEqual((1L, 1), (shohin.Id_Tax, shohin.IsZaiko));
		Assert.AreEqual(1, Common.DeserializeObject<MasterTokui>("{}")!.IsZaiko);
		Assert.AreEqual(1L, Common.DeserializeObject<MasterMaterial>("{}")!.Id_Tax);
		Assert.AreEqual(1, Common.DeserializeObject<Tran02Material>("{}")!.IsPay);
	}

	static void Check<T, TValue>(T source, Func<T, TValue> value, TValue expected) where T : new() {
		Assert.AreEqual(expected, value(Common.DeserializeObject<T>(Common.SerializeObject(source!))!), "JSON往復");
		Assert.AreEqual(expected, value(Common.CloneObject(source)), "複製");
	}
}
