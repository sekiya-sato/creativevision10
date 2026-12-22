namespace CvHhtWasm.Core;

/// <summary>見出しの項目</summary>
public enum HhtField { DenDay, Tanto, Shop, HanKubun, DenNo, Customer, Tana, ToriSaki, Rate, HachuNo, NouhinDay, Kyakusu }

/// <summary>単価の決め方</summary>
public enum HhtPrice {
	/// <summary>店舗上代を初期値にし、変更できる</summary>
	Jodai,
	/// <summary>上代×掛率を初期値にし、変更できる</summary>
	JodaiRate,
	/// <summary>上代をそのまま使い、入力しない</summary>
	JodaiFixed,
	/// <summary>手入力（照会では原価が分からない）</summary>
	Manual,
}

/// <param name="Masters">コードを照合するHHTマスタの区分。空なら照合しない</param>
/// <param name="Required">空のまま次へ進めない項目</param>
public sealed record HhtFieldDef(HhtField Id, string Label, int MaxLength, bool Required, params string[] Masters) {
	/// <summary>バーコードで入力できる項目か。日付・区分・掛率・客数は対象外</summary>
	public bool Scannable => Id is not (HhtField.DenDay or HhtField.HanKubun or HhtField.Rate or HhtField.NouhinDay or HhtField.Kyakusu);
	/// <summary>数字だけを受け付ける項目か</summary>
	public bool Numeric => Masters.Length == 0 && Id != HhtField.Customer;
}

/// <summary>VULCAN区分ごとの入力定義</summary>
public sealed record HhtTypeDef(int Type, char Key, string Name, HhtPrice Price, string[] KubunNames, HhtFieldDef[] Fields) {
	private static readonly string[] Hanbai = ["プロパー", "セール"];
	private static readonly string[] HanbaiShahan = ["プロパー", "セール", "社販"];
	private static readonly string[] Itaku = ["買取", "委託"];

	private static readonly HhtFieldDef Day = new(HhtField.DenDay, "日付", 8, true);
	private static readonly HhtFieldDef Tanto = new(HhtField.Tanto, "担当", 6, true, "TAN");
	private static readonly HhtFieldDef Kubun = new(HhtField.HanKubun, "区分", 1, true);
	private static readonly HhtFieldDef DenNo = new(HhtField.DenNo, "伝票NO", 8, false);
	private static readonly HhtFieldDef Customer = new(HhtField.Customer, "顧客CD", 13, false);
	private static readonly HhtFieldDef Rate = new(HhtField.Rate, "掛率%", 5, false);
	private static readonly HhtFieldDef Shiire = Tori("仕入先", "SIR");
	private static readonly HhtFieldDef Tokui = Tori("得意先", "TOK");

	private static HhtFieldDef Shop(string label, params string[] masters) => new(HhtField.Shop, label, 8, true, masters.Length == 0 ? ["SOK"] : masters);
	private static HhtFieldDef Tori(string label, string master) => new(HhtField.ToriSaki, label, 8, true, master);

	public static IReadOnlyList<HhtTypeDef> All { get; } = [
		new(1, '1', "店頭売上", HhtPrice.Jodai, HanbaiShahan, [Day, Tanto, Shop("店舗"), Kubun, Customer]),
		new(2, '2', "店頭返品", HhtPrice.Jodai, HanbaiShahan, [Day, Tanto, Shop("店舗"), Kubun, Customer]),
		new(3, '3', "入庫", HhtPrice.JodaiFixed, Itaku, [Day, Tanto, Shop("入庫先"), Kubun, DenNo, Tori("出庫元", "SOK"), Rate]),
		new(4, '4', "出庫", HhtPrice.JodaiFixed, Itaku, [Day, Tanto, Shop("出庫元"), Kubun, DenNo, Tori("移動先", "SOK"), Rate]),
		new(5, '5', "仕入", HhtPrice.Manual, [], [Day, Tanto, Shop("倉庫"), DenNo, Shiire, new(HhtField.HachuNo, "発注NO", 8, false)]),
		new(6, '6', "仕入返品", HhtPrice.Manual, [], [Day, Tanto, Shop("倉庫"), DenNo, Shiire]),
		// 棚卸は売仕店も対象（HhtProcess.ResolveStocktakeSoko）。売仕店はHHTマスタの得意先側に出力される
		new(7, '7', "棚卸", HhtPrice.JodaiFixed, [], [Day, Tanto, Shop("倉庫", "SOK", "TOK"), new(HhtField.Tana, "棚番", 8, false)]),
		new(8, '8', "発注", HhtPrice.Manual, [], [Day, Tanto, Shop("倉庫"), DenNo, Shiire, new(HhtField.NouhinDay, "納品日", 8, false)]),
		new(9, '9', "卸売", HhtPrice.JodaiRate, Hanbai, [Day, Tanto, Shop("倉庫"), Kubun, DenNo, Tokui, Rate]),
		new(10, 'A', "卸返品", HhtPrice.JodaiRate, Hanbai, [Day, Tanto, Shop("倉庫"), Kubun, DenNo, Tokui, Rate]),
		new(11, 'B', "移動", HhtPrice.JodaiFixed, Itaku, [Day, Tanto, Shop("出庫元"), Kubun, DenNo, Tori("移動先", "SOK"), Rate]),
		new(12, 'C', "客数", HhtPrice.JodaiFixed, [], [Day, Tanto, Shop("店舗"), new(HhtField.Kyakusu, "客数", 8, true)]),
	];
}
