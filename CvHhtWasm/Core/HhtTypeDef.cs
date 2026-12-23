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

/// <summary>VULCAN区分ごとの入力定義。項目の並びは「HHT基本仕様書」に合わせる</summary>
public sealed record HhtTypeDef(int Type, string Name, HhtPrice Price, string[] KubunNames, HhtFieldDef[] Fields) {
	/// <summary>
	/// 区分の入力番号の開始値。売上・返品は 0:プロパー、入庫・出庫・卸売・卸返は 1:買取/1:プロパー から始まる（仕様書の画面）。
	/// 送信値はどの区分も 0 始まり（VULCANファイルレイアウト）。
	/// </summary>
	public int KubunBase => Type is 3 or 4 or 9 or 10 ? 1 : 0;
	/// <summary>売価計算（値引・均一）を使える区分か</summary>
	public bool HasPriceCalc => Price == HhtPrice.Jodai;
	/// <summary>合計数量を数える単位</summary>
	public string TotalKeyName => Type switch { 1 or 2 => "日付", 7 => "棚番", _ => "伝票NO" };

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

	/// <summary>設定画面の自店コード。売仕店の端末は棚卸だけで使うので得意先側も許す</summary>
	public static HhtFieldDef OwnShop { get; } = Shop("自店", "SOK", "TOK");

	public static IReadOnlyList<HhtTypeDef> All { get; } = [
		new(1, "店頭売上", HhtPrice.Jodai, HanbaiShahan, [Day, Shop("店舗"), Tanto, Kubun, Customer]),
		new(2, "店頭返品", HhtPrice.Jodai, HanbaiShahan, [Day, Shop("店舗"), Tanto, Kubun, Customer]),
		new(3, "入庫", HhtPrice.JodaiFixed, Itaku, [Day, Shop("入庫先"), Tanto, Tori("出庫元", "SOK"), Rate, Kubun, DenNo]),
		new(4, "出庫", HhtPrice.JodaiFixed, Itaku, [Day, Shop("出庫元"), Tanto, Tori("移動先", "SOK"), Rate, Kubun, DenNo]),
		new(5, "仕入", HhtPrice.Manual, [], [Day, Shop("倉庫"), Tanto, Shiire, DenNo, new(HhtField.HachuNo, "発注NO", 8, false)]),
		new(6, "仕入返品", HhtPrice.Manual, [], [Day, Shop("倉庫"), Tanto, Shiire, DenNo]),
		// 棚卸は売仕店も対象（HhtProcess.ResolveStocktakeSoko）。売仕店はHHTマスタの得意先側に出力される
		new(7, "棚卸", HhtPrice.JodaiFixed, [], [Day, Shop("倉庫", "SOK", "TOK"), Tanto, new(HhtField.Tana, "棚番", 8, false)]),
		new(8, "発注", HhtPrice.Manual, [], [Day, Shop("倉庫"), Tanto, Shiire, new(HhtField.NouhinDay, "納品日", 8, false), DenNo]),
		new(9, "卸売", HhtPrice.JodaiRate, Hanbai, [Day, Shop("倉庫"), Tanto, Tokui, Rate, Kubun, DenNo]),
		new(10, "卸返品", HhtPrice.JodaiRate, Hanbai, [Day, Shop("倉庫"), Tanto, Tokui, Rate, Kubun, DenNo]),
		// 移動に買取・委託の区分は無い（レイアウトは 9 固定）
		new(11, "移動", HhtPrice.JodaiFixed, [], [Day, Shop("出庫元"), Tanto, Tori("移動先", "SOK"), Rate, DenNo]),
		new(12, "客数", HhtPrice.JodaiFixed, [], [Day, Shop("店舗"), Tanto, new(HhtField.Kyakusu, "客数", 8, true)]),
	];
}

public enum HhtMenuAction { Input, Send, Receive, Delete }

/// <summary>メニューの1項目。Type は Action が Input のときだけ持つ</summary>
public sealed record HhtMenuItem(char Key, string Name, HhtMenuAction Action, HhtTypeDef? Type = null) {
	/// <summary>
	/// 番号は「HHT基本仕様書」のメニューに合わせる。2頁目の 3:移変（レイアウトに区分が無い）と
	/// 4:出検・5:入検（仕様書で開発中）は未対応のため欠番にする。
	/// </summary>
	public static IReadOnlyList<IReadOnlyList<HhtMenuItem>> Pages { get; } = [
		[Of('1', 1), Of('2', 2), Of('3', 3), Of('4', 4), Of('5', 5), Of('6', 6), Of('7', 7), Of('8', 8), Of('9', 11), new('0', "送信", HhtMenuAction.Send)],
		[Of('1', 9), Of('2', 10), Of('6', 12), new('7', "受信", HhtMenuAction.Receive), new('8', "削除", HhtMenuAction.Delete)],
	];

	private static HhtMenuItem Of(char key, int type) => new(key, HhtTypeDef.All[type - 1].Name, HhtMenuAction.Input, HhtTypeDef.All[type - 1]);
}
