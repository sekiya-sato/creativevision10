using CommunityToolkit.Mvvm.ComponentModel;
using CvBase.Share;
using Newtonsoft.Json;
using NPoco;

namespace CvBase;

public interface ITranDetail {
	public string DenDay { get; set; }
	public long Id_Soko { get; set; }
	public int CalcFlag { get; }
	public List<Tran99Meisai>? Jmeisai { get; set; }
}
/// <summary>
/// 消費税を持つ伝票（売上/店舗売上/仕入/受注/発注）。
/// <para>
/// Tax/Total は各伝票クラス固有の列で <see cref="TranAllHeader"/> には無いため、
/// 明細別消費税の再計算を伝票種によらず共通で書けるようにこの形で束ねる。
/// </para>
/// </summary>
public interface ITranTax {
	public long Tax1 { get; set; }
	public long Tax2 { get; set; }
	public long Tax3 { get; set; }
	public long TaxableAmount1 { get; set; }
	public long TaxableAmount2 { get; set; }
	public long TaxableAmount3 { get; set; }
	/// <summary>総合計（明細金額合計 + 消費税）</summary>
	public long Total { get; set; }
}
public interface ITranIdo {
	public long Id { get; set; }
	public string DenDay { get; set; }
	public long Id_Ido { get; set; }
	public int CalcFlag { get; }
	/// <summary>移動先の名称スナップショット。Tran05Ido/Tran10IdoOut/Tran11IdoIn が同じ形で持つ</summary>
	public CodeNameView VIdo { get; set; }
	/// <summary>関連No1。積送入庫(Tran11IdoIn)では積送出庫(Tran10IdoOut)のIdをセットする</summary>
	public long RelateNo1 { get; set; }
	/// <summary>手入力No</summary>
	public string ManualNo { get; set; }
}
public interface ITranSoko {
	public long Id { get; set; }
	public string DenDay { get; set; }
	public long Id_Soko { get; set; }
	public int CalcFlag { get; }
}
/// <summary>
/// 引当数(<see cref="SummaryRealStock.ReserveQty"/>)の源泉となるトランザクション。
/// <para>
/// <see cref="ITranSoko"/> が実在庫(<see cref="SummaryRealStock.Su"/>)を動かすのに対し、こちらは引当だけを動かす。
/// <see cref="EndFlag"/>=0 の行の <see cref="Su"/> が、倉庫+SKU（<see cref="SummaryRealStock"/>）および
/// <c>substr(DenDay,1,6)</c>+倉庫+SKU（<see cref="SummaryStock"/>）の引当数へ集計される。
/// 差分加減算ではなく対象キーの引き直しで更新するため、通常更新値とRebuild値は必ず一致する。
/// 集計は <c>SummaryDb.CalcHaibun2Reserve</c> / <c>SummaryDb.CalcReserveQtyAll</c> が行う。
/// </para>
/// </summary>
public interface ITranReserve {
	public long Id { get; set; }
	/// <summary>配分指示日 yyyyMMdd。上6桁が <c>SummaryStock.SumMonth</c> になる</summary>
	public string DenDay { get; set; }
	public long Id_Soko { get; set; }
	public long Id_Shohin { get; set; }
	public long Id_Col { get; set; }
	public long Id_Siz { get; set; }
	public int Su { get; set; }
	/// <summary>0=未入庫(引当中) / 1=入庫済み(引当解除)</summary>
	public int EndFlag { get; set; }
	/// <summary>入荷済み数。仕入配分(区分0)はこの数だけを引当に積む</summary>
	public int ArrivedSu { get; set; }
}

/// <summary>
/// Tran系ファイルの出庫・入庫の区分、売上・仕入の区分などの共通的なコードを定義するクラス
/// </summary>
[Comment("トランザクション：伝票の入出庫区分・売上仕入区分などの共通コード定義 実テーブルを持たない")]
public class TranCalcBase {
	/// <summary>
	/// 取引区分(Kubun)から計算フラグを得る。20〜39（返品・値引）が −1、それ以外は +1。
	/// <para>
	/// 在庫調整(<see cref="Tran61Chosei"/>)はこの規則に従わない。調整の符号は調整理由
	/// (<see cref="ChoseiRiyu.CalcFlag(int)"/>)が決め、明細 Su に符号付きで格納される。
	/// </para>
	/// </summary>
	public static int GetKubunCalcFlag(int kubun) => kubun is >= 20 and <= 39 ? -1 : 1;

	/// <summary>
	/// 在庫、入庫、出庫、移動中のフラグを取得する
	/// </summary>
	/// <param name="tableName"></param>
	/// <returns>在庫、入庫、出庫、移動中のフラグ</returns>
	public static Tuple<int, int, int, int> GetCalcSoko(string tableName, bool invertFlag = false) {
		var ret = new Tuple<int, int, int, int>(0, 0, 0, 0);
		if (tableName == nameof(Tran00Uriage)) {
			ret = new Tuple<int, int, int, int>(-1, 0, 1, 0);
		}
		else if (tableName == nameof(Tran01Tenuri)) {
			ret = new Tuple<int, int, int, int>(-1, 0, 1, 0);
		}
		else if (tableName == nameof(Tran03Shiire)) {
			ret = new Tuple<int, int, int, int>(1, 1, 0, 0);
		}
		else if (tableName == nameof(Tran05Ido)) {
			ret = new Tuple<int, int, int, int>(-1, 0, 1, 0);
		}
		else if (tableName == nameof(Tran10IdoOut)) {
			ret = new Tuple<int, int, int, int>(-1, 0, 1, 0);
		}
		else if (tableName == nameof(Tran11IdoIn)) {
			ret = new Tuple<int, int, int, int>(0, 0, 0, 0);
		}
		else if (tableName == nameof(Tran61Chosei)) {
			// 調整は実在庫を動かすが入出庫ではない。内訳は AdjustQty(GetCalcAdjust)へ積む
			ret = new Tuple<int, int, int, int>(1, 0, 0, 0);
		}
		// Tran12Jyuchu Tran13Hachu Tran60Tana
		if (invertFlag) {
			var inverted = new Tuple<int, int, int, int>(
				ret.Item1 * -1,
				ret.Item2 * -1,
				ret.Item3 * -1,
				ret.Item4 * -1
			);
			ret = inverted;
		}
		return ret;
	}

	/// <summary>
	/// 出荷売上とみなす出荷先の店種区分。1=卸先 / 3=売仕店（決定 G4 / I4）。
	/// <para>
	/// 0=倉庫 と 6=直営店 は移動伝票の対象であり、受注残を消化しない。
	/// 受注残の判定（サーバー側 <c>CompletionDb</c>）と受注残完了設定画面の残数表示で同じ値を使う。
	/// 卸先への出荷だけが受注消化に入り、倉庫・直営店への移動では受注残を減らさない。
	/// </para>
	/// </summary>
	public const string ShukkaTenTypes = "1,3";

	/// <summary>
	/// 調整数(<see cref="SummaryStock.AdjustQty"/>)へ積むフラグを取得する。
	/// <para>
	/// 在庫調整(<see cref="Tran61Chosei"/>)だけが 1 を返す。入出庫と区別して受払表へ出すために
	/// <see cref="GetCalcSoko"/> の4フラグとは別に持つ。
	/// </para>
	/// </summary>
	public static int GetCalcAdjust(string tableName, bool invertFlag = false) {
		var ret = tableName == nameof(Tran61Chosei) ? 1 : 0;
		return invertFlag ? ret * -1 : ret;
	}

	/// <summary>
	/// 移動先基準で在庫計算のためのフラグを取得する。移動中は移動先の在庫に予定として割り当てる
	/// </summary>
	/// <param name="tableName"></param>
	/// <returns>在庫、入庫、出庫、移動中のフラグ</returns>
	public static Tuple<int, int, int, int> GetCalcIdosaki(string tableName, bool invertFlag = false) {
		var ret = new Tuple<int, int, int, int>(0, 0, 0, 0);
		if (tableName == nameof(Tran05Ido)) {
			ret = new Tuple<int, int, int, int>(1, 1, 0, 0);
		}
		else if (tableName == nameof(Tran10IdoOut)) {
			ret = new Tuple<int, int, int, int>(0, 0, 0, 1);
		}
		else if (tableName == nameof(Tran11IdoIn)) {
			ret = new Tuple<int, int, int, int>(1, 1, 0, -1);
		}
		if (invertFlag) {
			var inverted = new Tuple<int, int, int, int>(
				ret.Item1 * -1,
				ret.Item2 * -1,
				ret.Item3 * -1,
				ret.Item4 * -1
			);
			ret = inverted;
		}
		return ret;
	}
	/// <summary>
	/// 税額計算（端数処理あり）絶対値で端数処理して符号を戻す
	/// </summary>
	/// <param name="taxableAmount">課税対象額</param>
	/// <param name="taxRate">税率%</param>
	/// <param name="rounding">端数処理</param>
	/// <returns></returns>
	/// <exception cref="ArgumentOutOfRangeException"></exception>
	public static long RoundTax(long taxableAmount, int taxRate, EnumRounding rounding) {
		if (taxableAmount == 0 || taxRate == 0)
			return 0;
		long value = checked(taxableAmount * taxRate); // オーバーフローチェック 税率10%で922,337兆円まで

		bool negative = value < 0;
		long abs = Math.Abs(value);

		(long quotient, long remainder) = Math.DivRem(abs, 100);

		long result = rounding switch {
			EnumRounding.Floor => quotient,
			EnumRounding.Round => quotient + (remainder >= 50 ? 1 : 0),
			EnumRounding.Ceiling => quotient + (remainder != 0 ? 1 : 0),
			_ => throw new ArgumentOutOfRangeException(nameof(rounding))
		};

		return negative ? -result : result;
	}

}

/// <summary>
/// 共通トランザクション（ヘッダ）
/// <para>
/// V*列（VShain/VSoko など CodeNameView 型の列）は<b>伝票作成時点のマスタ名称を保持する監査値</b>であり、
/// マスタが改名されても伝播しない（意図的な仕様）。現行名称が必要な場合は Id_* から参照先マスタをJOINすること。
/// </para>
/// <para>
/// Master系のV*列は逆に<b>常に現行名称へ同期される</b>（CvDomainLogic/MasterCascadeDb がマスタ更新時に伝播）。
/// つまり「V*列が時点値か現行値か」はテーブル種別（Tran系/Master系）だけで判別できる。
/// マスタ名称の同期はMasterCascadeDbで行い、Tran系の監査値へは伝播させない。
/// </para>
/// </summary>
[Comment("トランザクション：共通伝票ヘッダ Tran00Uriage等の基底で単独の実テーブルは作成しない")]
public partial class TranAllHeader : BaseDbClass, ITranDetail {
	/// <summary>
	/// 計上日（yyyyMMdd）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[OldTableCommentAttr("在庫計上日")]
	[Comment("計上日（yyyyMMdd）")]
	public partial string DenDay { get; set; } = "19010101";
	/// <summary>
	/// 社員ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[OldTableCommentAttr("入力社員CD")]
	[Comment("社員ユニークキー")]
	public partial long Id_Shain { get; set; }
	/// <summary>
	/// 社員データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("社員データ")]
	public partial CodeNameView VShain { get; set; } = new();
	/// <summary>
	/// 倉庫キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterTokui), tenType: 0)]
	[OldTableCommentAttr("倉庫CD")]
	[Comment("倉庫キー")]
	public partial long Id_Soko { get; set; }
	/// <summary>
	/// 倉庫データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("倉庫データ")]
	public partial CodeNameView VSoko { get; set; } = new();
	/// <summary>
	/// 計算フラグ（1:+ -1:-, 0:計算除外 集計処理で返品を考慮するために使用）
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引区分", "getCalcFlag により算出")]
	[Comment("計算フラグ（1:+ -1:-、 0:計算除外 集計処理で返品を考慮するために使用）")]
	public partial int CalcFlag { get; protected set; } = 1;
	/// <summary>
	/// 数量合計
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("数量合計")]
	[Comment("数量合計")]
	public partial int SuTotal { get; set; }
	/// <summary>
	/// 金額合計
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("明細金額合計")]
	[Comment("金額合計")]
	public partial long KingakuTotal { get; set; }
	/// <summary>
	/// 上代合計
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("上代合計")]
	[Comment("上代合計")]
	public partial long JodaiTotal { get; set; }
	/// <summary>
	/// 下代合計
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("下代合計")]
	[Comment("下代合計")]
	public partial long GedaiTotal { get; set; }
	/// <summary>
	/// 値引: 合計からの
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("値引1 + 値引2 + 値引3")]
	[Comment("値引: 合計からの")]
	public partial long Nebiki00Total { get; set; }
	/// <summary>
	/// 値引: 明細積上げ
	/// </summary>
	[ObservableProperty]
	[Comment("値引: 明細積上げ")]
	public partial long Nebiki01Meisai { get; set; }
	/// <summary>
	/// ヘッダメモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]

	[OldTableCommentAttr("メモ")]
	[Comment("ヘッダメモ")]
	public partial string Memo { get; set; } = string.Empty;
	/// <summary>
	/// 詳細内容
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(1000)]
	[Comment("詳細内容")]
	public partial BaseDetailClass? Jdetail { get; set; }
	/// <summary>
	/// 明細リスト
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(4000)]
	[Comment("明細リスト")]
	public partial List<Tran99Meisai>? Jmeisai { get; set; }
	/// <summary>
	/// 旧データ SEQ_NO
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("HC$TRAN_TORI0.SEQ_NO")]
	[Comment("旧データ SEQ_NO")]
	public partial long OldSeqNo { get; set; }
}

/// <summary>
/// 共通トランザクション（明細）
/// </summary>
[OldTableCommentAttr("HC$tran_tori1", "Tran60Tana は HC$tran_tana1")]
[Comment("トランザクション：共通伝票明細サブテーブル 伝票ヘッダの Jmeisai にJSONで格納する")]
public sealed partial class Tran99Meisai : ObservableObject {
	/// <summary>
	/// 行No
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("行NO")]
	[Comment("行No")]
	public partial int No { get; set; }
	/// <summary>
	/// 区分（Max2桁 0:Pプロパー 1:Sセール）
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("明細取引区分")]
	[Comment("区分（Max2桁 0:Pプロパー 1:Sセール）")]
	public partial int Kubun { get; set; } = 0;
	/// <summary>
	/// 商品ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShohin))]
	[Comment("商品ユニークキー")]
	public partial long Id_Shohin { get; set; }
	/// <summary>
	/// 商品CD
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]

	[OldTableCommentAttr("商品CD")]
	[Comment("商品CD")]
	public partial string Code_Shohin { get; set; } = string.Empty;
	/// <summary>
	/// 商品名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[OldTableCommentAttr("明細名称")]
	[Comment("商品名")]
	public partial string Mei_Shohin { get; set; } = string.Empty;
	/// <summary>
	/// 入力JANコード
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("JANCODE")]
	[Comment("入力JANコード")]
	public partial string JanCode { get; set; } = string.Empty;
	/// <summary>
	/// 色
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(DerivedShohinColSiz), additionalInfo: $"{nameof(DerivedShohinColSiz)}に存在する色")]
	[Comment("色")]
	public partial long Id_Col { get; set; }
	/// <summary>
	/// カラーCD
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("色CD")]
	[Comment("カラーCD")]
	public partial string Code_Col { get; set; } = string.Empty;
	/// <summary>
	/// カラー名
	/// </summary>
	[ObservableProperty]
	[Comment("カラー名")]
	public partial string Mei_Col { get; set; } = string.Empty;
	/// <summary>
	/// サイズ
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(DerivedShohinColSiz), additionalInfo: $"{nameof(DerivedShohinColSiz)}に存在するサイズ")]
	[Comment("サイズ")]
	public partial long Id_Siz { get; set; }
	/// <summary>
	/// サイズCD
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("サイズCD")]
	[Comment("サイズCD")]
	public partial string Code_Siz { get; set; } = string.Empty;
	/// <summary>
	/// サイズ名
	/// </summary>
	[ObservableProperty]
	[Comment("サイズ名")]
	public partial string Mei_Siz { get; set; } = string.Empty;
	/// <summary>
	/// 数量
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("数量")]
	[Comment("数量")]
	public partial int Su { get; set; }
	/// <summary>
	/// 単価
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("単価")]
	[Comment("単価")]
	public partial int Tanka { get; set; }
	/// <summary>
	/// 金額
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("金額")]
	[Comment("金額 数量*単価")]
	public partial long Kingaku { get; set; }
	/// <summary>
	/// 上代（単価）
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("上代単価")]
	[Comment("上代: 単価（金額は 数量*上代 で算出する）")]
	public partial int Jodai { get; set; }
	/// <summary>
	/// 下代（単価）
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("下代単価")]
	[Comment("下代: 単価（金額は 数量*下代 で算出する）")]
	public partial int Gedai { get; set; }
	/// <summary>
	/// 値引: 合計からの
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("明細値引")]
	[Comment("値引: 合計からの")]
	public partial long Nebiki00 { get; set; }
	/// <summary>
	/// 値引: 明細1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("明細値引1")]
	[Comment("値引: 明細1")]
	public partial long Nebiki01 { get; set; }
	/// <summary>
	/// 値引: 明細2
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("小計値引 + 小計値引1")]
	[Comment("値引: 明細2")]
	public partial long Nebiki02 { get; set; }
	/// <summary>
	/// 消費税区分（MasterSysTax.Id 1-3）。入力時点の MasterShohin.Id_Tax のスナップショット。
	/// 0 は非課税。棚卸・在庫調整・移動系の明細では未使用（常に0）
	/// </summary>
	[ObservableProperty]
	[Comment("消費税区分（0:非課税/未使用）")]
	public partial long Id_Tax { get; set; } = 0;
	/// <summary>
	/// 明細税額の計算に使用した消費税率(%)。伝票日付時点の値のスナップショット（監査・再表示用）
	/// </summary>
	[ObservableProperty]
	[Comment("適用消費税率(%)（未使用時0）")]
	public partial int TaxRate { get; set; } = 0;
	/// <summary>
	/// 明細ごとの消費税額。明細金額と同じ符号で保持し、返品区分の符号はヘッダ Kubun の CalcFlag が決める
	/// </summary>
	[ObservableProperty]
	[Comment("明細消費税額（未使用時0）")]
	public partial long Tax { get; set; } = 0;
	/// <summary>
	/// 社員ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[Comment("社員ユニークキー")]
	public partial long Id_Shain { get; set; }
	/// <summary>
	/// 社員CD
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("社員CD")]
	public partial string Code_Shain { get; set; } = string.Empty;
	/// <summary>
	/// 社員名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[Comment("社員名")]
	public partial string Mei_Shain { get; set; } = string.Empty;
	/// <summary>
	/// 明細メモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]
	[OldTableCommentAttr("明細メモ")]
	[Comment("明細メモ")]
	public partial string Memo { get; set; } = string.Empty;
}

/// <summary>
/// 共通トランザクション（入金/支払ヘッダ）
/// </summary>
[Comment("トランザクション：入金/支払共通ヘッダ Tran06Nyukin/Tran07Shiharai の基底で単独の実テーブルは作成しない")]
public partial class TranKinHeader : BaseDbClass {
	/// <summary>
	/// 掛計上日（yyyyMMdd）。売掛・買掛の集計、元帳、消込画面はこの日付を基準にする。
	/// <para>
	/// 2026-08-16 に <c>DenDay</c> から改名した。売上(<see cref="Tran00Uriage.KakeDay"/>)・
	/// 仕入(<see cref="Tran03Shiire.KakeDay"/>)と同じ軸で扱うため、入金・支払も掛計上日を持つ。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[OldTableCommentAttr("掛計上日")]
	[Comment("掛計上日（yyyyMMdd） 売掛・買掛の集計、元帳、消込画面はこの日付を基準にする。 2026-08-16 に DenDay から改名した。")]
	public partial string KakeDay { get; set; } = "19010101";
	/// <summary>
	/// 社員ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[OldTableCommentAttr("入力社員CD")]
	[Comment("社員ユニークキー")]
	public partial long Id_Shain { get; set; }
	/// <summary>
	/// 社員データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("社員データ")]
	public partial CodeNameView VShain { get; set; } = new();
	/// <summary>
	/// 取引先キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterTokui), additionalInfo: $"入金は{nameof(MasterTokui)}, 支払は{nameof(MasterShiire)}")]
	[OldTableCommentAttr("取引先CD1  入金であればMasterTokui 支払であればMasterShiire")]
	[Comment("取引先キー")]
	public partial long Id_Torisaki { get; set; }
	/// <summary>
	/// 取引先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("取引先データ")]
	public partial CodeNameView VTori { get; set; } = new();
	/// <summary>
	/// 金額合計
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("明細金額合計")]
	[Comment("金額合計")]
	public partial long KingakuTotal { get; set; }
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	/// ヘッダメモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]
	[OldTableCommentAttr("メモ")]
	[Comment("ヘッダメモ")]
	public partial string Memo { get; set; } = string.Empty;
	/// <summary>
	/// 明細リスト
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(4000)]
	[Comment("明細リスト")]
	public partial List<TranKinMeisai>? Jmeisai { get; set; }
	/// <summary>
	/// 旧データ SEQ_NO
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("HC$TRAN_TORI0.SEQ_NO")]
	[Comment("旧データ SEQ_NO")]
	public partial long OldSeqNo { get; set; }
}

/// <summary>
/// 入金・支払トランザクション（明細）
/// </summary>
[OldTableCommentAttr("HC$tran_tori1")]
[Comment("トランザクション：入金/支払明細サブテーブル TranKinHeader.Jmeisai にJSONで格納する")]
public sealed partial class TranKinMeisai : ObservableObject {
	/// <summary>
	/// 行No
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("行NO")]
	[Comment("行No")]
	public partial int No { get; set; }
	/// <summary>
	/// 区分ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterMeisho), meishoKubun: MasterMeisho.KubunKin)]
	[Comment("区分ユニークキー")]
	public partial long Id_Kin { get; set; }
	/// <summary>
	/// 入金・支払CD
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]

	[OldTableCommentAttr("明細取引区分")]
	[Comment("入金・支払CD")]
	public partial string Code_Kin { get; set; } = string.Empty;
	/// <summary>
	/// 品名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[Comment("品名")]
	public partial string Mei_Kin { get; set; } = string.Empty;
	/// <summary>
	/// 金額
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("金額")]
	[Comment("金額")]
	public partial long Kingaku { get; set; }
	/// <summary>
	/// 明細メモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]
	[OldTableCommentAttr("明細メモ")]
	[Comment("明細メモ")]
	public partial string Memo { get; set; } = string.Empty;
}

/// <summary>
/// 入金 06 (取引先 売掛-)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(KakeDay))]
[KeyDml("nk2", false, [nameof(Id_Torisaki)])]
[Comment("トランザクション：入金データ 売掛に対する入金")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran06Nyukin : TranKinHeader {
}
/// <summary>
/// 支払 07 (取引先 買掛-)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(KakeDay))]
[KeyDml("nk2", false, [nameof(Id_Torisaki)])]
[Comment("トランザクション：支払データ 買掛に対する支払")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran07Shiharai : TranKinHeader {
}

/// <summary>
/// 棚卸 60 (倉庫 現在値)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk5", false, [nameof(Id_Soko), nameof(DenDay)])]
[Comment("トランザクション：棚卸データ 月末あるいは特定日の倉庫現在値")]
[OldTableCommentAttr("HC$tran_tana0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran60Tana : TranAllHeader {
	/// <summary>
	/// 棚番
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("棚番")]
	public partial string TanaNo { get; set; } = string.Empty;
}

/// <summary>
/// 在庫調整 61 (倉庫 増減)
/// <para>
/// 在庫強制調整入力と棚卸確定処理が作る調整専用伝票。
/// 棚卸差数を記録し、通常の入出庫伝票と区別して在庫へ反映する。
/// </para>
/// <para>
/// 伝票にしているのは「通常更新値 = Rebuild値」の品質原則を守るためである。
/// 集計テーブルへ直接書くと全件Rebuildで消えてしまうが、伝票にしておけば
/// 他の6伝票と同じ経路で再現できる。<see cref="SummaryStock.AdjustQty"/> へも積むため、
/// 受払表で入出庫と区別して表示できる。
/// </para>
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk5", false, [nameof(Id_Soko), nameof(DenDay)])]
[Comment("トランザクション：在庫調整データ 棚卸確定と在庫強制調整による在庫の増減")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran61Chosei : TranAllHeader, ITranSoko {
	/// <summary>
	/// 調整区分（<see cref="EnumChosei"/>）
	/// <para>
	/// 他伝票と異なり <see cref="TranCalcBase.GetKubunCalcFlag(int)"/> は適用しない。符号は
	/// 調整理由(Id_Riyu / <see cref="ChoseiRiyu.CalcFlag(int)"/>)が決め、明細 Su に符号付きで
	/// 格納されるため、CalcFlag は 1 固定とする。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[Comment("調整区分（EnumChosei）")]
	public partial int Kubun { get; set; } = (int)EnumChosei.Tanaoroshi;
	[Ignore]
	[JsonIgnore]
	public EnumChosei EnKubun {
		get => (EnumChosei)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	/// 調整理由Id（<see cref="MasterMeisho"/> の調整理由区分 <c>CHR</c>）。0 なら未設定。
	/// 理由コードの範囲で在庫の増減方向が決まる（<see cref="ChoseiRiyu.CalcFlag(int)"/>）。
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterMeisho), meishoKubun: MasterMeisho.KubunChoseiRiyu)]
	[Comment("調整理由Id（MasterMeishoのCHR区分）。0なら未設定")]
	public partial long Id_Riyu { get; set; }
	/// <summary>
	/// 棚卸年月 yyyyMM。棚卸確定処理が作った伝票だけ設定する。手動調整では空
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("棚卸年月 yyyyMM。棚卸確定処理が作った伝票だけ設定する。手動調整では空")]
	public partial string TanaMonth { get; set; } = string.Empty;
}

/// <summary>
/// 在庫調整の区分 CalcFlgは依存しない（<see cref="Tran61Chosei.Kubun"/>）
/// </summary>
public enum EnumChosei : int {
	/// <summary>棚卸確定処理が作った調整。実棚数と帳簿在庫の差を埋める</summary>
	[Comment("棚卸調整")]
	Tanaoroshi = 10,
	/// <summary>在庫強制調整入力から手で登録した調整</summary>
	[Comment("強制調整")]
	Kyosei = 20,
}

/// <summary>
/// 調整理由区分（<see cref="MasterMeisho"/> の <c>CHR</c> 区分）。強制調整(<see cref="EnumChosei.Kyosei"/>)の
/// 理由を表す。<see cref="Tran61Chosei.Id_Riyu"/> が指す名称行の <see cref="MasterMeisho.Code"/> を数値化して使う。
/// <para>
/// コード帯で在庫の増減方向（CalcFlag）が決まる。<b>10〜19 は加算(+)、20〜29 は減算(−)</b>。
/// 既定は 10 入庫 / 20 紛失 / 21 盗難 / 22 破損 / 23 検品ミス / 29 その他。
/// 入力画面は調整数を絶対値で受け取り、この符号を掛けて伝票へ積む。
/// </para>
/// </summary>
public static class ChoseiRiyu {
	/// <summary><see cref="MasterMeisho.Kubun"/> の値。</summary>
	public const string Kubun = MasterMeisho.KubunChoseiRiyu;

	/// <summary>理由コード → 在庫増減の符号。10〜19 は +1（加算）、それ以外（20〜29）は −1（減算）。</summary>
	public static int CalcFlag(int code) => code is >= 10 and <= 19 ? 1 : -1;

	/// <summary>理由コード文字列 → 符号。数値化できないときは −1（減算）とみなす。</summary>
	public static int CalcFlag(string code) => int.TryParse(code, out var n) ? CalcFlag(n) : -1;
}

/// <summary>
/// 本部売上 00 (倉庫 出)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, nameof(KakeDay))]
[KeyDml("nk3", false, [nameof(Id_Soko)])]
[KeyDml("nk4", false, [nameof(Id_Tokui)])]
[KeyDml("nk5", false, [nameof(Id_Tokui), nameof(DenDay)])]
[Comment("トランザクション：本部売上データ 得意先に対する売掛計上と倉庫からの出庫")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran00Uriage : TranAllHeader, ITranSoko, ITranTax {
	/// <summary>
	/// 掛計上日（yyyyMMdd）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[OldTableCommentAttr("掛計上日")]
	[Comment("掛計上日（yyyyMMdd）")]
	public partial string KakeDay { get; set; } = "19010101";
	/// <summary>
	/// 得意先キー
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引先CD1")]
	[ForeignKey(nameof(MasterTokui), tenType: 1)]
	[Comment("得意先キー")]
	public partial long Id_Tokui { get; set; }
	/// <summary>
	/// 得意先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("得意先データ")]
	public partial CodeNameView VTokui { get; set; } = new();
	/// <summary>
	/// 請求フラグ
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPay))]
	[OldTableCommentAttr("掛計上FLG")]
	[Comment("請求フラグ")]
	public partial int IsPay { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPay {
		get => (EnumYesNo)IsPay;
		set => IsPay = (int)value;
	}
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[OldTableCommentAttr("取引区分")]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}

	[Ignore]
	[JsonIgnore]
	public EnumUri00 EnKubun {
		get => (EnumUri00)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	///	関連No2
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO2")]
	[Comment("関連No2")]
	public partial long RelateNo2 { get; set; }
	/// <summary>
	/// 掛率
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("掛率1")]
	[Comment("掛率")]
	public partial int Rate { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 消費税合計（Tax1+Tax2+Tax3）。一覧グリッド表示用の派生値であり DB 列ではない。
	/// <para>
	/// 旧Tax列を税区分別のTax1/2/3へ分割し、各税区分の確定税額を保持する。
	/// 一覧グリッドの行は Tran モデルが DataContext になるため ViewModel 側では賄えず、ここに置く。
	/// ResultColumn により DDL 生成（ExDatabase.GetSqlColumns）と部分更新の対象から外れる。
	/// </para>
	/// </summary>
	[ResultColumn]
	[JsonIgnore]
	public long Tax => Tax1 + Tax2 + Tax3;
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 税計算単位 0=請求、1=伝票
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumTaxCalcUnit))]
	[Comment("税計算単位 0=請求、1=伝票")]
	public partial int TaxCalcUnit { get; set; } = 0;
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;
	/// <summary>
	/// 納品書発行済FLG。納品書印刷で立て、納品書未発行チェックリストで 0 を抽出する。
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPrint))]
	[Comment("納品書発行済FLG。納品書印刷で立て、納品書未発行チェックリストで 0 を抽出する。")]
	public partial int IsPrint { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPrint {
		get => (EnumYesNo)IsPrint;
		set => IsPrint = (int)value;
	}
	/// <summary>
	/// 消込済FLG。0=未消込 / 1=消込済。入金消込画面で伝票単位に立て、得意先元帳で `*` を印字する。
	/// <para>
	/// 充当金額・未充当金額は保持しない（部分消込は仕様対象外）。売掛残高は伝票金額ベースであり、
	/// この値は <see cref="SummaryUriKake"/> の集計へ影響しない。
	/// 消込は伝票単位の確認マークであり、入金・支払への金額充当や部分消込を表さない。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnEndFlag))]
	[Comment("消込済FLG。0=未消込 / 1=消込済。入金消込画面で伝票単位に立て、得意先元帳で * を印字する。 充当金額・未充当金額は保持しない（部分消込は仕様対象外）。")]
	public partial int EndFlag { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnEndFlag {
		get => (EnumYesNo)EndFlag;
		set => EndFlag = (int)value;
	}
}

public enum EnumUri00 : int {
	[Comment("P売上")]
	Uriage = 10,
	[Comment("S売上")]
	UriSale = 11,
	[Comment("P返品")]
	Henpin = 20,
	[Comment("S返品")]
	HenSale = 21,
	[Comment("値引")]
	Nebiki = 30,
	[Comment("消費税")]
	Tax = 99
}


/// <summary>
/// 店舗売上 01 (倉庫 出)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk3", false, [nameof(Id_Tenpo)])]
[KeyDml("nk4", false, nameof(Id_Customer))]
[KeyDml("nk5", false, [nameof(Id_Tenpo), nameof(DenDay)])]
[Comment("トランザクション：店舗売上データ 店舗に対する売上と店舗(倉庫)からの出庫")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
[KeyDml("nk8", false, nameof(PosClientSaleId))] // POS端末取引IDによる再送・取消の検索（空文字が重複するため一意にしない）
public sealed partial class Tran01Tenuri : TranAllHeader, ITranSoko, ITranTax {
	[ObservableProperty]
	[ColumnSizeDml(36)]
	[Comment("POSクライアントが採番した会計ID 二重登録を防ぐ冪等キー")]
	public partial string PosClientSaleId { get; set; } = string.Empty;
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(1000)]
	[Comment("POS会計の金種内訳（PosPaymentDetail をJSONで格納）")]
	public partial PosPaymentDetail JposPayment { get; set; } = new();
	/// <summary>
	/// 店舗キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterTokui), tenType: 6)]
	[OldTableCommentAttr("取引先CD1")]
	[Comment("店舗キー")]
	public partial long Id_Tenpo { get; set; }
	/// <summary>
	/// 店舗データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("店舗データ")]
	public partial CodeNameView VTenpo { get; set; } = new();
	/// <summary>
	/// 顧客キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterEndCustomer))]
	[OldTableCommentAttr("顧客TEL", "顧客CDに相当する列が旧DBに無く、顧客TELからMasterEndCustomerを解決したId")]
	[Comment("顧客キー")]
	public partial long Id_Customer { get; set; }
	/// <summary>
	/// 顧客データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("顧客データ")]
	public partial CodeNameView VCustomer { get; set; } = new();
	/// <summary>
	/// オフライン用顧客CD
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("顧客TEL")]
	[Comment("オフライン用顧客CD")]
	public partial string Code_Customer { get; set; } = string.Empty;
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[OldTableCommentAttr("取引区分")]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}

	[Ignore]
	[JsonIgnore]
	public EnumUri01 EnKubun {
		get => (EnumUri01)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }

	/// <summary>
	/// 掛率
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("掛率1")]
	[Comment("掛率")]
	public partial int Rate { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;
	/// <summary>
	/// 付与ポイント（基本・キャンペーン・ボーナスの有効付与合計、符号付き）。ポイント同期・再計算がサーバで設定し、入力値は使わない
	/// </summary>
	[ObservableProperty]
	[Comment("付与ポイント（基本・キャンペーン・ボーナスの有効付与合計、符号付き）。サーバが設定")]
	public partial long GrantPoint { get; set; }
	/// <summary>
	/// 使用ポイント（0以上。返品伝票は戻すポイント数を正数で持ち、CalcFlagで符号化する）
	/// </summary>
	[ObservableProperty]
	[Comment("使用ポイント（0以上。返品は戻すポイント数を正数で持ちCalcFlagで符号化）")]
	public partial long UsePoint { get; set; }
}

/// <summary>POS会計で受領した金種内訳</summary>
[Comment("トランザクション：POS会計の金種内訳サブテーブル Tran01Tenuri.JposPayment にJSONで格納する")]
public sealed class PosPaymentDetail {
	[Comment("現金受領額")]
	public int CashAmount { get; init; }
	[Comment("カード受領額")]
	public int CardAmount { get; init; }
	[Comment("その他決済の受領額")]
	public int OtherAmount { get; init; }
	[Comment("釣銭額")]
	public int ChangeAmount { get; init; }
	[Comment("会計（取消は取消操作）を行ったレジ番号 日次精算をレジ別に集計する")]
	public string RegisterNo { get; init; } = string.Empty;
}
public enum EnumUri01 : int {
	[Comment("P売上")]
	Uriage = 10,
	[Comment("S売上")]
	UriSale = 11,
	[Comment("社販売上")]
	UriShahan = 14,
	[Comment("P返品")]
	Henpin = 20,
	[Comment("S返品")]
	HenSale = 21,
	[Comment("社販返品")]
	HenShahan = 24,
	[Comment("消費税")]
	Tax = 99
}

/// <summary>
/// 仕入 03 (倉庫 入)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, nameof(KakeDay))]
[KeyDml("nk3", false, [nameof(Id_Soko)])]
[KeyDml("nk4", false, [nameof(Id_Shiire)])]
[KeyDml("nk5", false, [nameof(Id_Shiire), nameof(DenDay)])]
[Comment("トランザクション：仕入データ 仕入先に対する買掛計上と倉庫への入庫")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran03Shiire : TranAllHeader, ITranSoko, ITranTax {
	/// <summary>
	/// 掛計上日（yyyyMMdd）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[OldTableCommentAttr("掛計上日")]
	[Comment("掛計上日（yyyyMMdd）")]
	public partial string KakeDay { get; set; } = "19010101";
	/// <summary>
	/// 仕入先キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShiire))]
	[OldTableCommentAttr("取引先CD1")]
	[Comment("仕入先キー")]
	public partial long Id_Shiire { get; set; }
	/// <summary>
	/// 仕入先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("仕入先データ")]
	public partial CodeNameView VShiire { get; set; } = new();
	/// <summary>
	/// 支払フラグ
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPay))]
	[OldTableCommentAttr("掛計上FLG")]
	[Comment("支払フラグ")]
	public partial int IsPay { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPay {
		get => (EnumYesNo)IsPay;
		set => IsPay = (int)value;
	}
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[OldTableCommentAttr("取引区分")]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}
	[Ignore]
	[JsonIgnore]
	public EnumShiire EnKubun {
		get => (EnumShiire)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 掛率
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("掛率1")]
	[Comment("掛率")]
	public partial int Rate { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 消費税合計（Tax1+Tax2+Tax3）。一覧グリッド表示用の派生値であり DB 列ではない。
	/// <para>
	/// 旧Tax列を税区分別のTax1/2/3へ分割し、各税区分の確定税額を保持する。
	/// 一覧グリッドの行は Tran モデルが DataContext になるため ViewModel 側では賄えず、ここに置く。
	/// ResultColumn により DDL 生成（ExDatabase.GetSqlColumns）と部分更新の対象から外れる。
	/// </para>
	/// </summary>
	[ResultColumn]
	[JsonIgnore]
	public long Tax => Tax1 + Tax2 + Tax3;
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 税計算単位 0=請求、1=伝票
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumTaxCalcUnit))]
	[Comment("税計算単位 0=請求、1=伝票")]
	public partial int TaxCalcUnit { get; set; } = 0;
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPrint))]
	[Comment("発行済FLG。伝票印刷で立てる（0=未発行 1=発行済）")]
	public partial int IsPrint { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPrint {
		get => (EnumYesNo)IsPrint;
		set => IsPrint = (int)value;
	}
	/// <summary>
	/// 消込済FLG。0=未消込 / 1=消込済。支払消込画面で伝票単位に立て、仕入先元帳で `*` を印字する。
	/// <para>
	/// 充当金額・未充当金額は保持しない（部分消込は仕様対象外）。買掛残高は伝票金額ベースであり、
	/// この値は <see cref="SummaryKaiKake"/> の集計へ影響しない。
	/// 消込は伝票単位の確認マークであり、入金・支払への金額充当や部分消込を表さない。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnEndFlag))]
	[Comment("消込済FLG。0=未消込 / 1=消込済。支払消込画面で伝票単位に立て、仕入先元帳で * を印字する。 充当金額・未充当金額は保持しない（部分消込は仕様対象外）。")]
	public partial int EndFlag { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnEndFlag {
		get => (EnumYesNo)EndFlag;
		set => EndFlag = (int)value;
	}
	/// <summary>
	/// 在庫加算対象か 0=在庫加算しない、1=在庫加算する。
	/// 消化仕入更新が生成する仕入だけ0とし、既存仕入・通常入力仕入は1で在庫・買掛集計結果を維持する
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumYesNo))]
	[Comment("在庫加算対象か 0=在庫加算しない、1=在庫加算する")]
	// 初期値が1のため、共通JSON設定(DefaultValueHandling.Ignore)では0が省略され、gRPC往復で1に戻る。0を必ず出力する。
	[JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
	public partial int IsStock { get; set; } = 1;
	/// <summary>
	/// 仕入の生成区分 0=手動・通常、1=消化仕入更新による自動生成（）
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumGeneratedKind))]
	[Comment("仕入の生成区分 0=手動・通常、1=消化仕入更新による自動生成")]
	public partial int GeneratedKind { get; set; } = 0;
}
public enum EnumShiire : int {
	[Comment("仕入")]
	Shiire = 10,
	[Comment("消化仕入")]
	SoldOnShiire = 15,
	[Comment("仕入返品")]
	Henpin = 20,
	[Comment("消化仕入返品")]
	SoldOnHenpin = 25,
	[Comment("値引")]
	Nebiki = 30,
	[Comment("消費税")]
	Tax = 99
}

/// <summary>
/// 生地・付属仕入（<see cref="Tran02Material.Kubun"/>）の区分。商品仕入（<see cref="EnumShiire"/>）と異なり消化仕入の区分は持たない。
/// </summary>
public enum EnumMaterialShiire : int {
	[Comment("仕入")]
	Shiire = 10,
	[Comment("仕入返品")]
	Henpin = 20,
	[Comment("値引")]
	Nebiki = 30,
	[Comment("消費税")]
	Tax = 99
}

/// <summary>
/// 生地・付属仕入 02 (仕入先 買掛+)
/// <para>
/// 買掛集計（<see cref="SummaryDb.CalcSummaryKaiKake"/> / <see cref="SummaryDb.CalcSummaryKaiShi"/>）は
/// <see cref="Tran03Shiire"/> と合算して <c>Id_Shiire</c> 軸に積む。区分ごとの振り分けは
/// <see cref="EnumMaterialShiire"/>（<see cref="Tran03Shiire"/> 用の<see cref="EnumShiire"/>とは別enum。消化仕入は無い）
/// で振り分け、区分99（消費税）は仕入ではなく消費税(<c>Tax</c>)へ全額を積む点が
/// <see cref="Tran03Shiire"/> と異なる（生地・付属の税調整目的の伝票として使うため）。
/// <see cref="Tran03Shiire"/>/<see cref="TranAllHeader"/> が前提とする倉庫実在庫連動
/// （<see cref="ITranSoko"/>/<see cref="ITranDetail"/>、色・サイズ別の <c>SuTotal</c> 等）は対象外のため、
/// それらのインターフェースは実装せず <see cref="TranCalcBase.GetCalcSoko"/> にも登録しない（在庫計算対象外）。
/// 区分（<see cref="Kubun"/>）は <see cref="Tran03Shiire"/> と別の専用enum <see cref="EnumMaterialShiire"/> を使い、買掛集計（<see cref="ITranTax"/>）へは
/// <see cref="Tran03Shiire"/> と同じ軸（<c>KakeDay</c> / <c>Id_Shiire</c>）で合算される。
/// </para>
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(KakeDay))]
[KeyDml("nk2", false, [nameof(Id_Shiire)])]
[KeyDml("nk5", false, [nameof(Id_Shiire), nameof(DenDay)])]
[Comment("トランザクション：生地・付属仕入データ MasterMaterialを明細に持つ")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran02Material : BaseDbClass, ITranTax {
	/// <summary>
	/// 計上日（yyyyMMdd）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("計上日（yyyyMMdd）")]
	public partial string DenDay { get; set; } = "19010101";
	/// <summary>
	/// 掛計上日（yyyyMMdd）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("掛計上日（yyyyMMdd）")]
	public partial string KakeDay { get; set; } = "19010101";
	/// <summary>
	/// 社員ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[Comment("社員ユニークキー")]
	public partial long Id_Shain { get; set; }
	/// <summary>
	/// 社員データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("社員データ")]
	public partial CodeNameView VShain { get; set; } = new();
	/// <summary>
	/// 仕入先キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShiire))]
	[Comment("仕入先キー")]
	public partial long Id_Shiire { get; set; }
	/// <summary>
	/// 仕入先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("仕入先データ")]
	public partial CodeNameView VShiire { get; set; } = new();
	/// <summary>
	/// 支払フラグ
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPay))]
	[Comment("支払フラグ")]
	// 初期値が1のため、共通JSON設定(DefaultValueHandling.Ignore)では0が省略され、gRPC往復で1に戻る。0を必ず出力する。
	[JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
	public partial int IsPay { get; set; } = 1;
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPay {
		get => (EnumYesNo)IsPay;
		set => IsPay = (int)value;
	}
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}
	[Ignore]
	[JsonIgnore]
	public EnumMaterialShiire EnKubun {
		get => (EnumMaterialShiire)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	/// 計算フラグ（1:+ -1:-, 0:計算除外 集計処理で返品を考慮するために使用）
	/// </summary>
	[ObservableProperty]
	[Comment("計算フラグ（1:+ -1:-、 0:計算除外 集計処理で返品を考慮するために使用）")]
	public partial int CalcFlag { get; internal set; } = 1;
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	/// 数量合計
	/// </summary>
	[ObservableProperty]
	[Comment("数量合計")]
	public partial int SuTotal { get; set; }
	/// <summary>
	/// 金額合計
	/// </summary>
	[ObservableProperty]
	[Comment("金額合計")]
	public partial long KingakuTotal { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)  ※Tran02Materialで扱う商品は全てId_Tax=1とみなす MasterMaterialがId_Taxを実装していない")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 消費税合計（Tax1+Tax2+Tax3）。一覧グリッド表示用の派生値であり DB 列ではない。
	/// <para>
	/// 旧Tax列を税区分別のTax1/2/3へ分割し、各税区分の確定税額を保持する。
	/// 一覧グリッドの行は Tran モデルが DataContext になるため ViewModel 側では賄えず、ここに置く。
	/// ResultColumn により DDL 生成（ExDatabase.GetSqlColumns）と部分更新の対象から外れる。
	/// </para>
	/// </summary>
	[ResultColumn]
	[JsonIgnore]
	public long Tax => Tax1 + Tax2 + Tax3;
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 税計算単位 0=請求、1=伝票
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumTaxCalcUnit))]
	[Comment("税計算単位 0=請求、1=伝票")]
	public partial int TaxCalcUnit { get; set; } = 0;
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;
	/// <summary>
	/// 発行済FLG
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnIsPrint))]
	[Comment("発行済FLG。伝票印刷で立てる（0=未発行 1=発行済）")]
	public partial int IsPrint { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnIsPrint {
		get => (EnumYesNo)IsPrint;
		set => IsPrint = (int)value;
	}
	/// <summary>
	/// 消込済FLG
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnEndFlag))]
	[Comment("消込済FLG。0=未消込 / 1=消込済。支払消込画面で伝票単位に立て、仕入先元帳で * を印字する。")]
	public partial int EndFlag { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnEndFlag {
		get => (EnumYesNo)EndFlag;
		set => EndFlag = (int)value;
	}
	/// <summary>
	/// ヘッダメモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]
	[Comment("ヘッダメモ")]
	public partial string Memo { get; set; } = string.Empty;
	/// <summary>
	/// 明細リスト
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(4000)]
	[Comment("明細リスト")]
	public partial List<Tran99MaterialMeisai>? Jmeisai { get; set; }
	/// <summary>
	/// 旧データ SEQ_NO
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("HC$TRAN_TORI0.SEQ_NO")]
	[Comment("旧データ SEQ_NO")]
	public partial long OldSeqNo { get; set; }
}

/// <summary>
/// 共通トランザクション（生地・付属仕入明細）
/// </summary>
[Comment("トランザクション：生地・付属仕入明細サブテーブル TranMaterialHeader.Jmeisai にJSONで格納する")]
public sealed partial class Tran99MaterialMeisai : ObservableObject {
	/// <summary>
	/// 行No
	/// </summary>
	[ObservableProperty]
	[Comment("行No")]
	public partial int No { get; set; }
	/// <summary>
	/// 生地・付属ユニークキー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterMaterial))]
	[Comment("生地・付属ユニークキー")]
	public partial long Id_Material { get; set; }
	/// <summary>
	/// 生地・付属CD
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("生地・付属CD")]
	public partial string Code_Material { get; set; } = string.Empty;
	/// <summary>
	/// 生地・付属名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[Comment("生地・付属名")]
	public partial string Mei_Material { get; set; } = string.Empty;
	/// <summary>
	/// 数量
	/// </summary>
	[ObservableProperty]
	[Comment("数量")]
	public partial int Su { get; set; }
	/// <summary>
	/// 単価
	/// </summary>
	[ObservableProperty]
	[Comment("単価")]
	public partial int Tanka { get; set; }
	/// <summary>
	/// 金額
	/// </summary>
	[ObservableProperty]
	[Comment("金額")]
	public partial long Kingaku { get; set; }
	/// <summary>
	/// 値引: 合計からの
	/// </summary>
	[ObservableProperty]
	[Comment("値引: 合計からの")]
	public partial long Nebiki00 { get; set; }
	/// <summary>
	/// 値引: 明細1
	/// </summary>
	[ObservableProperty]
	[Comment("値引: 明細1")]
	public partial long Nebiki01 { get; set; }
	/// <summary>
	/// 消費税区分（MasterSysTax.Id 1-3）。入力時点の MasterMaterial.Id_Tax のスナップショット。0は非課税
	/// </summary>
	[ObservableProperty]
	[Comment("消費税区分（0:非課税/未使用）")]
	public partial long Id_Tax { get; set; } = 0;
	/// <summary>
	/// 明細税額の計算に使用した消費税率(%)。伝票日付時点の値のスナップショット（監査・再表示用）
	/// </summary>
	[ObservableProperty]
	[Comment("適用消費税率(%)（未使用時0）")]
	public partial int TaxRate { get; set; } = 0;
	/// <summary>
	/// 明細ごとの消費税額。明細金額と同じ符号で保持し、返品区分の符号はヘッダ Kubun の CalcFlag が決める
	/// </summary>
	[ObservableProperty]
	[Comment("明細消費税額（未使用時0）")]
	public partial long Tax { get; set; } = 0;
	/// <summary>
	/// 明細メモ
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(200)]
	[Comment("明細メモ")]
	public partial string Memo { get; set; } = string.Empty;
	/// <summary>
	/// 費用を負担する商品。`0` = 諸掛ではない明細。既存明細は `Id_Shohin=0` として読める。
	/// JSON明細のためDDL変更・マイグレーションは不要
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShohin))]
	[Comment("費用を負担する商品。0=諸掛ではない明細")]
	public partial long Id_Shohin { get; set; } = 0;
	/// <summary>
	/// 伝票時点の商品コード。伝票時点の監査値でありマスタ改名を伝播しない（Tran系のV*規約）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(16)]
	[Comment("伝票時点の商品コード。マスタ改名を伝播しない")]
	public partial string Code_Shohin { get; set; } = string.Empty;
	/// <summary>
	/// 伝票時点の商品名。伝票時点の監査値でありマスタ改名を伝播しない（Tran系のV*規約）
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(80)]
	[Comment("伝票時点の商品名。マスタ改名を伝播しない")]
	public partial string Mei_Shohin { get; set; } = string.Empty;
}

/// <summary>
/// 移動 05 (倉庫 出, 移動先 入)
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk3", false, [nameof(Id_Ido)])]
[KeyDml("nk5", false, [nameof(Id_Soko), nameof(DenDay)])]
[KeyDml("nk6", false, [nameof(Id_Ido), nameof(DenDay)])]
[Comment("トランザクション：移動データ(即時) 倉庫からの出庫と移動先への入庫")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran05Ido : TranAllHeader, ITranIdo, ITranSoko {
	/// <summary>
	/// 移動先キー
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引先CD1")]
	[ForeignKey(nameof(MasterTokui))]
	[Comment("移動先キー")]
	public partial long Id_Ido { get; set; }
	/// <summary>
	/// 移動先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("移動先データ")]
	public partial CodeNameView VIdo { get; set; } = new();
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]

	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	/// 即時移動明細書発行済FLG。HHT 即時移動明細書の通常発行で立てる。
	/// </summary>
	[ObservableProperty]
	[Comment("即時移動明細書発行済FLG。HHT 即時移動明細書の通常発行で立てる。")]
	public partial int IsPrint { get; set; }
}

/// <summary>
/// 積送移動 10 (倉庫 出, 移動先 入) 仮
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk3", false, [nameof(Id_Ido)])]
[KeyDml("nk5", false, [nameof(Id_Soko), nameof(DenDay)])]
[KeyDml("nk6", false, [nameof(Id_Ido), nameof(DenDay)])]
[Comment("トランザクション：移動データ(積送出庫) 倉庫からの出庫、積送中在庫へ(移動先への入庫予定)")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran10IdoOut : TranAllHeader, ITranIdo, ITranSoko {
	/// <summary>
	/// 移動先キー
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引先CD1")]
	[ForeignKey(nameof(MasterTokui))]
	[Comment("移動先キー")]
	public partial long Id_Ido { get; set; }
	/// <summary>
	/// 移動先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("移動先データ")]
	public partial CodeNameView VIdo { get; set; } = new();
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]

	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
	/// <summary>
	/// 移動明細書発行済FLG。HHT 移動明細書の通常発行で立てる。
	/// </summary>
	[ObservableProperty]
	[Comment("移動明細書発行済FLG。HHT 移動明細書の通常発行で立てる。")]
	public partial int IsPrint { get; set; }
}
/// <summary>
/// 積送移動 11 (倉庫 出, 移動先 入) 実
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk2", false, [nameof(Id_Soko)])]
[KeyDml("nk3", false, [nameof(Id_Ido)])]
[KeyDml("nk5", false, [nameof(Id_Soko), nameof(DenDay)])]
[KeyDml("nk6", false, [nameof(Id_Ido), nameof(DenDay)])]
[Comment("トランザクション：移動データ(積送入庫) 積送中在庫(倉庫からの出庫)から移動先への入庫")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran11IdoIn : TranAllHeader, ITranIdo, ITranSoko {
	/// <summary>
	/// 移動先キー
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引先CD1")]
	[ForeignKey(nameof(MasterTokui))]
	[Comment("移動先キー")]
	public partial long Id_Ido { get; set; }
	/// <summary>
	/// 移動先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("移動先データ")]
	public partial CodeNameView VIdo { get; set; } = new();
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 手入力No
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[OldTableCommentAttr("手入力伝票NO")]
	[Comment("手入力No")]
	public partial string ManualNo { get; set; } = string.Empty;
}
/// <summary>
/// 受注 12
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk3", false, [nameof(Id_Soko)])]
[KeyDml("nk4", false, [nameof(Id_Tokui)])]
[KeyDml("nk5", false, [nameof(Id_Tokui), nameof(DenDay)])]
[Comment("トランザクション：受注データ 得意先に対する受注、本部売上になる場合は、本部売上データのRelateNo1に受注データのIdをセット")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran12Jyuchu : TranAllHeader, ITranTax {
	/// <summary>
	/// 得意先キー
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterTokui), tenType: 1)]
	[OldTableCommentAttr("取引先CD1")]
	[Comment("得意先キー")]
	public partial long Id_Tokui { get; set; }
	/// <summary>
	/// 得意先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("得意先データ")]
	public partial CodeNameView VTokui { get; set; } = new();
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[OldTableCommentAttr("取引区分")]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}
	[Ignore]
	[JsonIgnore]
	public EnumJuchu EnKubun {
		get => (EnumJuchu)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 掛率
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("掛率1")]
	[Comment("掛率")]
	public partial int Rate { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 消費税合計（Tax1+Tax2+Tax3）。一覧グリッド表示用の派生値であり DB 列ではない。
	/// <para>
	/// 旧Tax列を税区分別のTax1/2/3へ分割し、各税区分の確定税額を保持する。
	/// 一覧グリッドの行は Tran モデルが DataContext になるため ViewModel 側では賄えず、ここに置く。
	/// ResultColumn により DDL 生成（ExDatabase.GetSqlColumns）と部分更新の対象から外れる。
	/// </para>
	/// </summary>
	[ResultColumn]
	[JsonIgnore]
	public long Tax => Tax1 + Tax2 + Tax3;
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;
	/// <summary>
	/// 完了FLG。0=未完了 / 1=完了。受注残の管理に使う。
	/// <para>
	/// 出荷（<see cref="Tran00Uriage"/> の <see cref="Tran00Uriage.RelateNo1"/> に本伝票の Id をセットしたもので、
	/// 出荷先が卸先または売仕店のもの）が明細単位で全SKU充足した時点で 1 へ自動更新する。
	/// 受注残完了設定画面から手動で 1 にすることも、0 へ戻すこともできる。
	/// 1 の伝票は受注残管理表の集計対象から外す（SKUに残があっても完了とみなす）。
	/// 自動判定は全SKUの残数が0以下なら完了を立てるだけで、後から実績を訂正しても自動解除しない。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnEndFlag))]
	[Comment("完了FLG。0=未完了 / 1=完了。受注残の管理に使う。出荷が明細単位で全SKU充足した時点で1へ自動更新する。受注残完了設定画面から手動で変更できる。")]
	public partial int EndFlag { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnEndFlag {
		get => (EnumYesNo)EndFlag;
		set => EndFlag = (int)value;
	}
	/// <summary>
	/// 納品予定日 yyyyMMdd 8桁。空なら未設定。伝票単位で持ち、納期遅れ判定に使う（決定 6.2 / H1）。
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("納品予定日 yyyyMMdd 8桁。空なら未設定。伝票単位で持ち、納期遅れ判定に使う。")]
	public partial string NouhinDay { get; set; } = string.Empty;
}

public enum EnumJuchu : int {
	[Comment("受注")]
	Juchu = 10,
	[Comment("追加受注")]
	FollowUpJuchu = 11,
	[Comment("受注返品")]
	Henpin = 20,
	[Comment("値引")]
	Nebiki = 30,
	[Comment("その他")]
	Other = 99
}

/// <summary>
/// 発注 13
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[KeyDml("nk3", false, [nameof(Id_Soko)])]
[KeyDml("nk4", false, [nameof(Id_Shiire)])]
[KeyDml("nk5", false, [nameof(Id_Shiire), nameof(DenDay)])]
[Comment("トランザクション：発注データ 仕入先に対する発注、仕入になる場合は、仕入データのRelateNo1に発注データのIdをセット")]
[OldTableCommentAttr("HC$tran_tori0")]
[KeyDml("nk7", false, nameof(OldSeqNo))] // 旧SEQ_NOからの逆引き（再変換・関連伝票の張替で使う）
public sealed partial class Tran13Hachu : TranAllHeader, ITranTax {
	/// <summary>
	/// 仕入先キー
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("取引先CD1")]
	[ForeignKey(nameof(MasterShiire))]
	[Comment("仕入先キー")]
	public partial long Id_Shiire { get; set; }
	/// <summary>
	/// 仕入先データ
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("仕入先データ")]
	public partial CodeNameView VShiire { get; set; } = new();
	/// <summary>
	/// 区分（2桁 10-19,20-29,30,99）
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnKubun))]
	[OldTableCommentAttr("取引区分")]
	[Comment("区分（2桁 10-19、20-29、30、99）")]
	public partial int Kubun { get; set; } = 10;
	partial void OnKubunChanged(int value) {
		CalcFlag = TranCalcBase.GetKubunCalcFlag(value);
	}
	[Ignore]
	[JsonIgnore]
	public EnumHachu EnKubun {
		get => (EnumHachu)Kubun;
		set => Kubun = (int)value;
	}
	/// <summary>
	///	関連No1
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("関連伝票NO")]
	[Comment("関連No1")]
	public partial long RelateNo1 { get; set; }
	/// <summary>
	/// 掛率
	/// </summary>
	[ObservableProperty]
	[OldTableCommentAttr("掛率1")]
	[Comment("掛率")]
	public partial int Rate { get; set; }
	/// <summary>
	/// 消費税1
	/// </summary>
	[ObservableProperty]
	[Comment("消費税1  Id_Tax=1 Sum(明細消費税)")]
	public partial long Tax1 { get; set; }
	/// <summary>
	/// 消費税2
	/// </summary>
	[ObservableProperty]
	[Comment("消費税2  Id_Tax=2 Sum(明細消費税)")]
	public partial long Tax2 { get; set; }
	/// <summary>
	/// 消費税3
	/// </summary>
	[ObservableProperty]
	[Comment("消費税3  Id_Tax=3 Sum(明細消費税)")]
	public partial long Tax3 { get; set; }
	/// <summary>
	/// 消費税合計（Tax1+Tax2+Tax3）。一覧グリッド表示用の派生値であり DB 列ではない。
	/// <para>
	/// 旧Tax列を税区分別のTax1/2/3へ分割し、各税区分の確定税額を保持する。
	/// 一覧グリッドの行は Tran モデルが DataContext になるため ViewModel 側では賄えず、ここに置く。
	/// ResultColumn により DDL 生成（ExDatabase.GetSqlColumns）と部分更新の対象から外れる。
	/// </para>
	/// </summary>
	[ResultColumn]
	[JsonIgnore]
	public long Tax => Tax1 + Tax2 + Tax3;
	/// <summary>
	/// 課税対象額1
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額1  Id_Tax=1 Sum(明細金額)")]
	public partial long TaxableAmount1 { get; set; }
	/// <summary>
	/// 課税対象額2
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額2  Id_Tax=2 Sum(明細金額)")]
	public partial long TaxableAmount2 { get; set; }
	/// <summary>
	/// 課税対象額3
	/// </summary>
	[ObservableProperty]
	[Comment("課税対象額3  Id_Tax=3 Sum(明細金額)")]
	public partial long TaxableAmount3 { get; set; }
	/// <summary>
	/// 総合計
	/// </summary>
	[ObservableProperty]
	[Comment("総合計 KingakuTotal+Tax1+Tax2+Tax3")]
	public partial long Total { get; set; }
	/// <summary>
	/// 消費税端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("消費税端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int TaxRounding { get; set; } = 0;
	/// <summary>
	/// 完了FLG。0=未完了 / 1=完了。発注残の管理に使う。
	/// <para>
	/// 仕入（<see cref="Tran03Shiire"/> の <see cref="Tran03Shiire.RelateNo1"/> に本伝票の Id をセットしたもの）が
	/// 明細単位で全SKU充足した時点で 1 へ自動更新する。
	/// 発注残完了設定画面から手動で 1 にすることも、0 へ戻すこともできる。
	/// 1 の伝票は発注残管理表の集計対象から外す（SKUに残があっても完了とみなす）。
	/// 自動判定は全SKUの残数が0以下なら完了を立てるだけで、後から実績を訂正しても自動解除しない。
	/// </para>
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(EnEndFlag))]
	[Comment("完了FLG。0=未完了 / 1=完了。発注残の管理に使う。仕入が明細単位で全SKU充足した時点で1へ自動更新する。発注残完了設定画面から手動で変更できる。")]
	public partial int EndFlag { get; set; }
	[Ignore]
	[JsonIgnore]
	public EnumYesNo EnEndFlag {
		get => (EnumYesNo)EndFlag;
		set => EndFlag = (int)value;
	}
	/// <summary>
	/// 納品予定日 yyyyMMdd 8桁。空なら未設定。伝票単位で持ち、納期遅れ判定に使う（決定 6.2 / H1）。
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("納品予定日 yyyyMMdd 8桁。空なら未設定。伝票単位で持ち、納期遅れ判定に使う。")]
	public partial string NouhinDay { get; set; } = string.Empty;
}

public enum EnumHachu : int {
	[Comment("発注")]
	Hachu = 10,
	[Comment("追加発注")]
	Tsuika = 11,
	[Comment("自動発注")]
	Jido = 15,
	[Comment("発注返品")]
	Henpin = 20,
	[Comment("値引")]
	Nebiki = 30,
	[Comment("その他")]
	Other = 99
}


/// <summary>
/// ハンディターミナルのデータ
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(DenDay))]
[Comment("トランザクション：ハンディターミナルのデータ")]
public sealed partial class TranHhtData : BaseDbClass {
	/// <summary>
	/// 店舗 文字  8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("店舗 文字 8")]
	public partial string Shop { get; set; } = string.Empty;
	/// <summary>
	/// 日付 文字  8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("日付 文字 8")]
	public partial string DenDay { get; set; } = "19010101";
	/// <summary>
	/// 処理区分 文字  2
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(2)]
	[Comment("処理区分 文字 2")]
	public partial string Kubun { get; set; } = string.Empty;
	/// <summary>
	/// 伝票NO	数値	8
	/// </summary>
	[ObservableProperty]
	[Comment("伝票NO 数値 8")]
	public partial long DenNo { get; set; }
	/// <summary>
	/// 担当者	文字	6
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("担当者 文字 6")]
	public partial string Tanto { get; set; } = string.Empty;
	/// <summary>
	/// 取引先	文字	8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("取引先 文字 8")]
	public partial string Tori { get; set; } = string.Empty;
	/// <summary>
	/// 品番	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("品番 文字 20")]
	public partial string Hinban { get; set; } = string.Empty;
	/// <summary>
	/// カラー	文字	8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("カラー 文字 8")]
	public partial string Color { get; set; } = string.Empty;
	/// <summary>
	/// サイズ	文字	8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("サイズ 文字 8")]
	public partial string Size { get; set; } = string.Empty;
	/// <summary>
	/// 元上代	数値	8
	/// </summary>
	[ObservableProperty]
	[Comment("元上代 数値 8")]
	public partial int MotoJodai { get; set; }
	/// <summary>
	/// 上代	数値	8
	/// </summary>
	[ObservableProperty]
	[Comment("上代 数値 8")]
	public partial int Jodai { get; set; }
	/// <summary>
	/// 下代	数値	8
	/// </summary>
	[ObservableProperty]
	[Comment("下代 数値 8")]
	public partial int Gedai { get; set; }
	/// <summary>
	/// 数量	数値	5
	/// </summary>
	[ObservableProperty]
	[Comment("数量 数値 5")]
	public partial int Su { get; set; }
	/// <summary>
	/// 店舗2	文字	8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("店舗2 文字 8")]
	public partial string Shop2 { get; set; } = string.Empty;
	/// <summary>
	/// セールFLG	文字	1
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(1)]
	[Comment("セールFLG 文字 1")]
	public partial string SaleFlg { get; set; } = string.Empty;
	/// <summary>
	/// 棚番	文字	10
	/// </summary>
	[ObservableProperty]
	[Comment("棚番 文字 10")]
	public partial int TanaNo { get; set; } = 0;
	/// <summary>
	/// 関連伝票NO	数値	8
	/// </summary>
	[ObservableProperty]
	[Comment("関連伝票NO 数値 8")]
	public partial long RelateDenNo { get; set; }
	/// <summary>
	/// 掛率	数値	6.3
	/// </summary>
	[ObservableProperty]
	[Comment("掛率 数値 6.3")]
	public partial decimal Kakeritsu { get; set; }
	/// <summary>
	/// 納品日	文字	8
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("納品日 文字 8")]
	public partial string NouhinDay { get; set; } = string.Empty;
	/// <summary>
	/// JANコード1	文字	13
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(13)]
	[Comment("JANコード1 文字 13")]
	public partial string Jan1 { get; set; } = string.Empty;
	/// <summary>
	/// JANコード2	文字	13
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(13)]
	[Comment("JANコード2 文字 13")]
	public partial string Jan2 { get; set; } = string.Empty;
	/// <summary>
	/// 予備03	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備03 文字 20")]
	public partial string Yobi03 { get; set; } = string.Empty;
	/// <summary>
	/// 予備04	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備04 文字 20")]
	public partial string Yobi04 { get; set; } = string.Empty;
	/// <summary>
	/// 予備05	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備05 文字 20")]
	public partial string Yobi05 { get; set; } = string.Empty;

	/// <summary>
	/// 予備06	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備06 文字 20")]
	public partial string Yobi06 { get; set; } = string.Empty;
	/// <summary>
	/// 予備07	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備07 文字 20")]
	public partial string Yobi07 { get; set; } = string.Empty;
	/// <summary>
	/// 予備08	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備08 文字 20")]
	public partial string Yobi08 { get; set; } = string.Empty;
	/// <summary>
	/// 予備09	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備09 文字 20")]
	public partial string Yobi09 { get; set; } = string.Empty;
	/// <summary>
	/// 予備10	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備10 文字 20")]
	public partial string Yobi10 { get; set; } = string.Empty;
	/// <summary>
	/// 予備11	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備11 文字 20")]
	public partial string Yobi11 { get; set; } = string.Empty;
	/// <summary>
	/// 予備12	文字	20
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(20)]
	[Comment("予備12 文字 20")]
	public partial string Yobi12 { get; set; } = string.Empty;
	/// <summary>
	/// 入力ファイル名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[Comment("入力ファイル名")]
	public partial string FileName { get; set; } = string.Empty;
	/// <summary>
	/// 行No
	/// </summary>
	[ObservableProperty]
	[Comment("行No")]
	public partial int LineNo { get; set; }
	/// <summary>
	/// HhtdataからTran系各テーブルへの変換日時(vdu相当の日時データ)
	/// </summary>
	[ObservableProperty]
	[Comment("HhtdataからTran系各テーブルへの変換日時(vdu相当の日時データ)")]
	public partial long VdCnvDate { get; set; }
}

/// <summary>
/// VULCANデータレイアウト 一次取込用テーブル
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("nk1", false, nameof(BackupFileName))]
[KeyDml("nk2", false, nameof(VdCnvDate))]
[Comment("トランザクション：VULCANデータレイアウトハンディのデータ")]
public sealed partial class TranVulcanHht : BaseDbClass {
	/// <summary>
	/// VULCANタイプ  1:売上, 2:返品, 3:入庫, 4:出庫, 5:仕入, 6:仕入返品, 7:棚卸, 8:発注, 9:卸売, 10:卸返品, 11:移動, 12:客数
	/// ファイルレイアウト 1桁:1-9,A-Cで表現されているが、数値に変換して格納する
	/// </summary>
	[ObservableProperty]
	[Comment("VULCANタイプ 1:売上、 2:返品、 3:入庫、 4:出庫、 5:仕入、 6:仕入返品、 7:棚卸、 8:発注、 9:卸売、 10:卸返品、 11:移動、 12:客数 ファイルレイアウト 1桁:1-9、A-Cで表現されているが、数値に変換して格納する")]
	public partial int Type0 { get; set; } = 0;

	/// <summary>
	/// HT No  1-999の数値を格納する。VULCANのファイルレイアウトでは3桁の文字列で表現されているが、数値に変換して格納する
	/// </summary>
	[ObservableProperty]
	[Comment("HT No 1-999の数値を格納する。VULCANのファイルレイアウトでは3桁の文字列で表現されているが、数値に変換して格納する")]
	public partial int HhtNo { get; set; } = 0;
	/// <summary>
	/// SerialNo 1-9999の数値を格納する。VULCANのファイルレイアウトでは5桁の文字列で表現されているが、数値に変換して格納する
	/// </summary>
	[ObservableProperty]
	[Comment("SerialNo 1-9999の数値を格納する。VULCANのファイルレイアウトでは5桁の文字列で表現されているが、数値に変換して格納する")]
	public partial int Serial { get; set; } = 0;
	/// <summary>
	/// 日付 yyyyMMdd 8桁の文字列で表現
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("日付 yyyyMMdd 8桁の文字列で表現")]
	public partial string DenDay { get; set; } = "19010101";
	/// <summary>
	/// 店舗 文字  8 前'0'埋め
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("店舗 文字 8 前0埋め")]
	public partial string Shop { get; set; } = string.Empty;
	/// <summary>
	/// 担当者	文字	6 前'0'埋め
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("担当者 文字 6 前0埋め")]
	public partial string Tanto { get; set; } = string.Empty;
	/// <summary>
	/// 販売区分 1桁 0:プロパー,1:セール, 9:未使用 (入庫と出庫の場合は 0:買取, 1:委託)
	/// </summary>
	[ObservableProperty]
	[Comment("販売区分 1桁 0:プロパー、1:セール、 9:未使用 (入庫と出庫の場合は 0:買取、 1:委託)")]
	public partial int HanKubun { get; set; } = 9;
	/// <summary>
	/// 伝票番号 13桁 先頭8桁に0埋で数値を格納する。(売上と返品の場合は顧客CD 13桁、客数の場合は先頭8桁0埋で客数)
	/// </summary>
	[ColumnSizeDml(13)]
	[ObservableProperty]
	[Comment("伝票番号 13桁 先頭8桁に0埋で数値を格納する。(売上と返品の場合は顧客CD 13桁、客数の場合は先頭8桁0埋で客数)")]
	public partial string DenNo { get; set; } = string.Empty;
	/// <summary>
	/// JAN 1段目
	/// </summary>
	[ColumnSizeDml(13)]
	[ObservableProperty]
	[Comment("JAN 1段目")]
	public partial string Jan1 { get; set; } = string.Empty;
	/// <summary>
	/// JAN 2段目
	/// </summary>
	[ColumnSizeDml(13)]
	[ObservableProperty]
	[Comment("JAN 2段目")]
	public partial string Jan2 { get; set; } = string.Empty;

	/// <summary>
	/// 数量 6桁 先頭に'0'か'-'、5桁数値を格納する。
	/// </summary>
	[ObservableProperty]
	[Comment("数量 6桁 先頭に0か-、5桁数値を格納する。")]
	public partial int Su { get; set; } = 0;
	/// <summary>
	/// 単価 9桁数値を格納する。
	/// </summary>
	[ObservableProperty]
	[Comment("単価 9桁数値を格納する。")]
	public partial int Tanka { get; set; } = 0;
	/// <summary>
	/// 取引先 文字 8 前'0'埋め
	/// </summary>
	[ColumnSizeDml(8)]
	[ObservableProperty]
	[Comment("取引先 文字 8 前0埋め")]
	public partial string ToriSaki { get; set; } = string.Empty;
	/// <summary>
	/// 掛率 文字 5桁 前'0'埋めで 999.9 を格納する。仕入の場合は発注番号8桁、発注の場合は納品日8桁を格納する。
	/// </summary>
	[ColumnSizeDml(8)]
	[ObservableProperty]
	[Comment("掛率 文字 5桁 前0埋めで 999.9 を格納する。仕入の場合は発注番号8桁、発注の場合は納品日8桁を格納する。")]
	public partial string KakeRitsu { get; set; } = string.Empty;
	/// <summary>
	/// 1取込ファイルの総件数 5桁数値
	/// </summary>
	[ObservableProperty]
	[Comment("1取込ファイルの総件数 5桁数値")]
	public partial int TotalCnt { get; set; } = 0;
	/// <summary>
	/// 予備空白	文字	6
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("予備空白 文字 6")]
	public partial string Filler { get; set; } = string.Empty;
	/// <summary>
	/// バックアップファイル名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(100)]
	[Comment("バックアップファイル名")]
	public partial string BackupFileName { get; set; } = string.Empty;
	/// <summary>
	/// 行No
	/// </summary>
	[ObservableProperty]
	[Comment("行No")]
	public partial int LineNo { get; set; }
	/// <summary>
	/// Local PCのコンピュータ名
	/// </summary>
	[ObservableProperty]
	[Comment("Local PCのコンピュータ名")]
	public partial string? ComputerName { get; set; } = null;
	/// <summary>
	/// Local PCのユーザ名
	/// </summary>
	[ObservableProperty]
	[Comment("Local PCのユーザ名")]
	public partial string? UserName { get; set; } = null;
	/// <summary>
	/// HhtdataからTran系各テーブルへの変換日時(vdu相当の日時データ)
	/// </summary>
	[ObservableProperty]
	[Comment("HhtdataからTran系各テーブルへの変換日時(vdu相当の日時データ)")]
	public partial long VdCnvDate { get; set; }
	/// <summary>
	/// 対象テーブル名
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(30)]
	[Comment("対象テーブル名")]
	public partial string TargetTableName { get; set; } = string.Empty;
	/// <summary>
	/// 対象テーブルの対象レコードID
	/// </summary>
	[ObservableProperty]
	[Comment("対象テーブルの対象レコードID")]
	public partial long TargetId { get; set; }
	/// <summary>
	/// 変換エラー内容
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(1000)]
	[Comment("変換エラー内容")]
	public partial string ErrorMsg { get; set; } = string.Empty;
}


/// <summary>
/// トランザクション：商品原価履歴。1行=1計上月×1商品×1原価方式。
/// 月次原価計算（最終仕入原価更新・総平均原価更新）と評価替えの双方が <see cref="ChangeKind"/> で書き分けて書き込む
/// 。
/// <para>
/// `TranGenka` は旧CV.netでは「伝票No・日付(年月+末)・セールCD・評価区分・OFF率・[商品CD]上代・掛率・元原価・新原価」を
/// 持つ手入力の原価変更伝票（評価替え登録）として予約されていたが、この構想は採らない。
/// セール連動OFF率は上代一括変更の `Scope` が担い、原価側に別系統の適用範囲は作らない（詳細は ）。
/// </para>
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("uk1", true, [nameof(SumMonth), nameof(Id_Shohin), nameof(CostMethod), nameof(ChangeKind)])]
[KeyDml("nk1", false, [nameof(Id_Shohin), nameof(EffectiveDay)])]
[KeyDml("nk2", false, nameof(BatchId))]
[KeyDml("nk3", false, nameof(SourceRevalId))]
[Comment("トランザクション：商品原価履歴。1行=1計上月×1商品×1原価方式。月次原価計算と評価替えの双方がChangeKindで書き分ける")]
public sealed partial class TranGenka : BaseDbClass {
	/// <summary>
	/// 更新実行ID。保存時は空文字不可
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(36)]
	[Comment("更新実行ID。保存時は空文字不可")]
	public partial string BatchId { get; set; } = string.Empty;
	/// <summary>
	/// 対象計上月。保存時は6桁年月必須
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("対象計上月。保存時は6桁年月必須")]
	public partial string SumMonth { get; set; } = string.Empty;
	/// <summary>
	/// 原価適用日
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("原価適用日")]
	public partial string EffectiveDay { get; set; } = "19010101";
	/// <summary>
	/// 原価方式 0=基準・固定、1=最終仕入、2=総平均
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostMethod))]
	[Comment("原価方式 0=基準・固定、1=最終仕入、2=総平均")]
	public partial int CostMethod { get; set; } = 0;
	/// <summary>
	/// 原価履歴の発生要因 0=月次原価計算、1=評価替え
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostChangeKind))]
	[Comment("原価履歴の発生要因 0=月次原価計算、1=評価替え")]
	public partial int ChangeKind { get; set; } = 0;
	/// <summary>
	/// 評価替え実行ヘッダ。`ChangeKind=0` は0
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(TranGenkaReval))]
	[Comment("評価替え実行ヘッダ。ChangeKind=0は0")]
	public partial long SourceRevalId { get; set; } = 0;
	/// <summary>
	/// 商品ID。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShohin))]
	[Comment("商品ID。保存時は1以上")]
	public partial long Id_Shohin { get; set; } = 0;
	/// <summary>
	/// 計算時点の商品コード・名称
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("計算時点の商品コード・名称")]
	public partial CodeNameView VShohin { get; set; } = new();
	/// <summary>
	/// 計算前原価
	/// </summary>
	[ObservableProperty]
	[Comment("計算前原価")]
	public partial int BeforeCost { get; set; } = 0;
	/// <summary>
	/// 計算後原価。通常計算行は1円以上
	/// </summary>
	[ObservableProperty]
	[Comment("計算後原価。通常計算行は1円以上")]
	public partial int AfterCost { get; set; } = 0;
	/// <summary>
	/// 前月在庫数。最終仕入方式は0。評価替えは対象計上月末の在庫数
	/// </summary>
	[ObservableProperty]
	[Comment("前月在庫数。最終仕入方式は0。評価替えは対象計上月末の在庫数")]
	public partial long OpeningQty { get; set; } = 0;
	/// <summary>
	/// 前月在庫金額。最終仕入方式は0
	/// </summary>
	[ObservableProperty]
	[Comment("前月在庫金額。最終仕入方式は0")]
	public partial long OpeningAmount { get; set; } = 0;
	/// <summary>
	/// 対象期間の在庫加算仕入数。最終仕入方式は0
	/// </summary>
	[ObservableProperty]
	[Comment("対象期間の在庫加算仕入数。最終仕入方式は0")]
	public partial long PurchaseQty { get; set; } = 0;
	/// <summary>
	/// 対象期間の在庫加算仕入金額。最終仕入方式は0
	/// </summary>
	[ObservableProperty]
	[Comment("対象期間の在庫加算仕入金額。最終仕入方式は0")]
	public partial long PurchaseAmount { get; set; } = 0;
	/// <summary>
	/// 対象期間に算入した諸掛額。総平均原価方式のみ。最終仕入方式は0
	/// </summary>
	[ObservableProperty]
	[Comment("対象期間に算入した諸掛額。総平均原価方式のみ。最終仕入方式は0")]
	public partial long SundryAmount { get; set; } = 0;
	/// <summary>
	/// 最終仕入根拠の仕入伝票。それ以外は0
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(Tran03Shiire))]
	[Comment("最終仕入根拠の仕入伝票。それ以外は0")]
	public partial long SourceTranId { get; set; } = 0;
	/// <summary>
	/// 最終仕入根拠の明細No。それ以外は0。Jmeisai JSON配列内のNo値でありDB上の行は指さない
	/// </summary>
	[ObservableProperty]
	[Comment("最終仕入根拠の明細No。それ以外は0")]
	public partial int SourceLineNo { get; set; } = 0;
	/// <summary>
	/// 実行社員ID。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[Comment("実行社員ID。保存時は1以上")]
	public partial long Id_Shain { get; set; } = 0;
	/// <summary>
	/// 実行時点の社員コード・名称
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("実行時点の社員コード・名称")]
	public partial CodeNameView VShain { get; set; } = new();
}

/// <summary>
/// トランザクション：消化仕入更新が売上明細から生成した仕入明細との対応。
/// 売上1明細から生成できる仕入明細は1行だけ。
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("uk1", true, [nameof(SourceType), nameof(SourceId), nameof(SourceLineNo)])]
[KeyDml("nk1", false, nameof(SourceDay))]
[KeyDml("nk2", false, nameof(GeneratedShiireId))]
[KeyDml("nk3", false, [nameof(Id_Shiire), nameof(SourceDay)])]
[KeyDml("nk4", false, nameof(BatchId))]
[Comment("トランザクション：消化仕入更新による売上明細と自動生成仕入明細の対応")]
public sealed partial class TranConsumptionPurchaseLink : BaseDbClass {
	/// <summary>
	/// 消化仕入更新実行ID。保存時は空文字不可
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(36)]
	[Comment("消化仕入更新実行ID。保存時は空文字不可")]
	public partial string BatchId { get; set; } = string.Empty;
	/// <summary>
	/// 消化仕入の売上元テーブル種別 0=Tran00Uriage、1=Tran01Tenuri
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumConsumptionSourceType))]
	[Comment("消化仕入の売上元テーブル種別 0=Tran00Uriage、1=Tran01Tenuri")]
	public partial int SourceType { get; set; } = 0;
	/// <summary>
	/// 売上ヘッダID。保存時は1以上。参照先はSourceTypeによりTran00UriageまたはTran01Tenuriに切り替わるため
	/// 単一の[ForeignKey]は付けない
	/// </summary>
	[ObservableProperty]
	[Comment("売上ヘッダID。保存時は1以上")]
	public partial long SourceId { get; set; } = 0;
	/// <summary>
	/// 売上明細No。保存時は1以上。Jmeisai JSON配列内のNo値でありDB上の行は指さない
	/// </summary>
	[ObservableProperty]
	[Comment("売上明細No。保存時は1以上")]
	public partial int SourceLineNo { get; set; } = 0;
	/// <summary>
	/// 売上計上日。対象月検索用
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("売上計上日。対象月検索用")]
	public partial string SourceDay { get; set; } = "19010101";
	/// <summary>
	/// 生成時点の売上ヘッダまたは明細の最大Vdu
	/// </summary>
	[ObservableProperty]
	[Comment("生成時点の売上ヘッダまたは明細の最大Vdu")]
	public partial long SourceVdu { get; set; } = 0;
	/// <summary>
	/// 生成した仕入伝票。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(Tran03Shiire))]
	[Comment("生成した仕入伝票。保存時は1以上")]
	public partial long GeneratedShiireId { get; set; } = 0;
	/// <summary>
	/// 生成した仕入明細No。保存時は1以上。Jmeisai JSON配列内のNo値でありDB上の行は指さない
	/// </summary>
	[ObservableProperty]
	[Comment("生成した仕入明細No。保存時は1以上")]
	public partial int GeneratedLineNo { get; set; } = 0;
	/// <summary>
	/// 対象商品ID。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShohin))]
	[Comment("対象商品ID。保存時は1以上")]
	public partial long Id_Shohin { get; set; } = 0;
	/// <summary>
	/// 委託仕入先ID。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShiire))]
	[Comment("委託仕入先ID。保存時は1以上")]
	public partial long Id_Shiire { get; set; } = 0;
}

/// <summary>
/// トランザクション：評価替えの実行ヘッダ（条件・指定値・集計値）。`TranGenka` の `ChangeKind=1` 行は
/// `SourceRevalId` で本テーブルを指す。
/// </summary>
[PrimaryKey(nameof(Id), AutoIncrement = true)]
[KeyDml("uk1", true, nameof(BatchId))]
[KeyDml("nk1", false, [nameof(SumMonth), nameof(Status)])]
[KeyDml("nk2", false, nameof(EffectiveDay))]
[Comment("トランザクション：評価替えの実行ヘッダ（条件・指定値・集計値）")]
public sealed partial class TranGenkaReval : BaseDbClass {
	/// <summary>
	/// 評価替え実行ID。保存時は空文字不可
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(36)]
	[Comment("評価替え実行ID。保存時は空文字不可")]
	public partial string BatchId { get; set; } = string.Empty;
	/// <summary>
	/// 対象計上月。保存時は6桁年月必須
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(6)]
	[Comment("対象計上月。保存時は6桁年月必須")]
	public partial string SumMonth { get; set; } = string.Empty;
	/// <summary>
	/// 原価適用日。TranGenkaの同名列と同値
	/// </summary>
	[ObservableProperty]
	[ColumnSizeDml(8)]
	[Comment("原価適用日。TranGenkaの同名列と同値")]
	public partial string EffectiveDay { get; set; } = "19010101";
	/// <summary>
	/// 適用時点 0=月末、1=期末
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostRevalApplyPoint))]
	[Comment("適用時点 0=月末、1=期末")]
	public partial int ApplyPoint { get; set; } = 0;
	/// <summary>
	/// 実行時点のMasterSysman.CostMethod
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostMethod))]
	[Comment("実行時点のMasterSysman.CostMethod")]
	public partial int CostMethod { get; set; } = 0;
	/// <summary>
	/// 評価替え指定方式 1=率一括、2=金額一括。保存時は1か2
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostRevaluationMethod))]
	[Comment("評価替え指定方式 1=率一括、2=金額一括。保存時は1か2")]
	public partial int Method { get; set; } = 0;
	/// <summary>
	/// 掛率（整数%）。Method=1は1～100。Method=2は0
	/// </summary>
	[ObservableProperty]
	[Comment("掛率（整数%）。Method=1は1～100。Method=2は0")]
	public partial int RatePercent { get; set; } = 0;
	/// <summary>
	/// 指定単価（円）。Method=2は1以上。Method=1は0
	/// </summary>
	[ObservableProperty]
	[Comment("指定単価（円）。Method=2は1以上。Method=1は0")]
	public partial int FixedCost { get; set; } = 0;
	/// <summary>
	/// 端数単位。1、10、100円のみ（画面で指定）
	/// </summary>
	[ObservableProperty]
	[Comment("端数単位。1、10、100円のみ（画面で指定）")]
	public partial int RoundingUnit { get; set; } = 1;
	/// <summary>
	/// 端数処理 0=四捨五入、1=切上、2=切捨
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumRounding))]
	[Comment("端数処理 0=四捨五入、1=切上、2=切捨")]
	public partial int Rounding { get; set; } = 0;
	/// <summary>
	/// 集計単位 0=ブランド、1=アイテム、2=シーズン、3=メーカー、4=展示会
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostRevalGroupKey))]
	[Comment("集計単位 0=ブランド、1=アイテム、2=シーズン、3=メーカー、4=展示会")]
	public partial int GroupKey { get; set; } = 0;
	/// <summary>
	/// 抽出条件。項目・From・Toの行を配列で保持し、CodeNameViewで名称も残す
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(1000)]
	[Comment("抽出条件。項目・From・Toの行を配列で保持し、CodeNameViewで名称も残す")]
	public partial CostRevaluationCondition JCond { get; set; } = new();
	/// <summary>
	/// 対象品番数
	/// </summary>
	[ObservableProperty]
	[Comment("対象品番数")]
	public partial long TargetCount { get; set; } = 0;
	/// <summary>
	/// 対象数量計
	/// </summary>
	[ObservableProperty]
	[Comment("対象数量計")]
	public partial long TargetQty { get; set; } = 0;
	/// <summary>
	/// 元上代金額計
	/// </summary>
	[ObservableProperty]
	[Comment("元上代金額計")]
	public partial long JodaiAmount { get; set; } = 0;
	/// <summary>
	/// 在庫金額計（Σ BeforeCost × Qty）
	/// </summary>
	[ObservableProperty]
	[Comment("在庫金額計（Σ BeforeCost × Qty）")]
	public partial long BeforeAmount { get; set; } = 0;
	/// <summary>
	/// 評価減後金額計（Σ AfterCost × Qty）
	/// </summary>
	[ObservableProperty]
	[Comment("評価減後金額計（Σ AfterCost × Qty）")]
	public partial long AfterAmount { get; set; } = 0;
	/// <summary>
	/// 実行状態 0=有効、1=取消
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostRevalStatus))]
	[Comment("実行状態 0=有効、1=取消")]
	public partial int Status { get; set; } = 0;
	/// <summary>
	/// 実行社員ID。保存時は1以上
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(MasterShain))]
	[Comment("実行社員ID。保存時は1以上")]
	public partial long Id_Shain { get; set; } = 0;
	/// <summary>
	/// 実行時点の社員コード・名称
	/// </summary>
	[ObservableProperty]
	[SerializedColumn]
	[ColumnSizeDml(100)]
	[Comment("実行時点の社員コード・名称")]
	public partial CodeNameView VShain { get; set; } = new();
}

/// <summary>
/// `TranGenkaReval.JCond` のJSON構造。評価替えの抽出条件（項目選択式のFrom～To条件行の集合）を保持する。
/// 年度は選択項目に含めない（U-17。CV10 `MasterShohin` に年度に相当する列が無いため）。
/// 条件による履歴検索の用途はないため列展開せずJSON1列にしている（ U-21）。
/// </summary>
public sealed partial class CostRevaluationCondition : ObservableObject {
	/// <summary>
	/// 抽出条件行
	/// </summary>
	[ObservableProperty]
	[Comment("抽出条件行")]
	public partial List<CostRevaluationCondRow> Rows { get; set; } = [];
}

/// <summary>
/// 評価替え抽出条件の1行。`MasterJouDaiBulkChangeViewModel` の `JodaiCondRow` と同じ、項目選択式のFrom～Toである。
/// </summary>
public sealed partial class CostRevaluationCondRow : ObservableObject {
	/// <summary>
	/// 項目種別
	/// </summary>
	[ObservableProperty]
	[ForeignKey(nameof(EnumCostRevalCondField))]
	[Comment("項目種別")]
	public partial int FieldKind { get; set; } = 0;
	/// <summary>
	/// 選択項目のコード(FROM)
	/// </summary>
	[ObservableProperty]
	[Comment("選択項目のコード(FROM)")]
	public partial string CodeFrom { get; set; } = string.Empty;
	/// <summary>
	/// 選択項目のコード(TO)
	/// </summary>
	[ObservableProperty]
	[Comment("選択項目のコード(TO)")]
	public partial string CodeTo { get; set; } = string.Empty;
	/// <summary>
	/// 選択項目の名称データ(FROM)
	/// </summary>
	[ObservableProperty]
	[Comment("選択項目の名称データ(FROM)")]
	public partial CodeNameView VFrom { get; set; } = new();
	/// <summary>
	/// 選択項目の名称データ(TO)
	/// </summary>
	[ObservableProperty]
	[Comment("選択項目の名称データ(TO)")]
	public partial CodeNameView VTo { get; set; } = new();
}
