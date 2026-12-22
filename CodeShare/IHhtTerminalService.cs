using ProtoBuf.Grpc;
using System.Globalization;
using System.Runtime.Serialization;
using System.ServiceModel;

namespace CodeShare;

/// <summary>HHT端末のログイン。パスワードをそのまま送るため、localhost 以外では HTTPS で送ること。</summary>
[DataContract]
public sealed record class HhtLoginRequest {
	[DataMember(Order = 1)]
	public string LoginId { get; set; } = string.Empty;
	[DataMember(Order = 2)]
	public string Password { get; set; } = string.Empty;
}

/// <summary>ログイン結果</summary>
[DataContract]
public sealed record class HhtLoginReply {
	/// <summary>成功=0 / ID・パスワード不一致=-1 / 期限切れ・社員未割当=-2</summary>
	[DataMember(Order = 1)]
	public int Result { get; set; }
	[DataMember(Order = 2)]
	public string Token { get; set; } = string.Empty;
}

/// <summary>HHTマスタ取得リクエスト（項目なし）</summary>
[DataContract]
public sealed record class HhtMasterRequest {
}

/// <summary>HHTマスタの1件</summary>
[DataContract]
public sealed record class HhtMasterItem {
	/// <summary>SIR=仕入先 / SOK=倉庫・店舗 / TAN=担当者 / TOK=得意先</summary>
	[DataMember(Order = 1)]
	public string Kubun { get; set; } = string.Empty;
	[DataMember(Order = 2)]
	public string Code { get; set; } = string.Empty;
	[DataMember(Order = 3)]
	public string Name { get; set; } = string.Empty;
}

/// <summary>HHTマスタ</summary>
[DataContract]
public sealed record class HhtMasterReply {
	[DataMember(Order = 1)]
	public List<HhtMasterItem> Items { get; set; } = [];
}

/// <summary>受信済みの最終シリアルの照会</summary>
[DataContract]
public sealed record class HhtLastSerialRequest {
	[DataMember(Order = 1)]
	public int HhtNo { get; set; }
}

/// <summary>受信済みの最終シリアル。受信済みデータが無ければ0</summary>
[DataContract]
public sealed record class HhtLastSerialReply {
	[DataMember(Order = 1)]
	public int LastSerial { get; set; }
}

/// <summary>商品照会</summary>
[DataContract]
public sealed record class HhtItemRequest {
	[DataMember(Order = 1)]
	public string Barcode { get; set; } = string.Empty;
	/// <summary>2段バーコードの下段。1段なら空</summary>
	[DataMember(Order = 2)]
	public string Barcode2 { get; set; } = string.Empty;
	/// <summary>VULCAN区分。上代の適用対象（店舗/得意先）を決める</summary>
	[DataMember(Order = 3)]
	public int Type0 { get; set; }
	[DataMember(Order = 4)]
	public string ShopCode { get; set; } = string.Empty;
	[DataMember(Order = 5)]
	public string ToriSaki { get; set; } = string.Empty;
	/// <summary>上代の判定日（伝票日付）</summary>
	[DataMember(Order = 6)]
	public string DenDay { get; set; } = string.Empty;
}

/// <summary>商品照会の結果</summary>
[DataContract]
public sealed record class HhtItemReply {
	[DataMember(Order = 1)]
	public bool Found { get; set; }
	[DataMember(Order = 2)]
	public string ProductCode { get; set; } = string.Empty;
	[DataMember(Order = 3)]
	public string ProductName { get; set; } = string.Empty;
	[DataMember(Order = 4)]
	public string ColorName { get; set; } = string.Empty;
	[DataMember(Order = 5)]
	public string SizeName { get; set; } = string.Empty;
	[DataMember(Order = 6)]
	public int UnitPrice { get; set; }
	/// <summary>複数の商品に一致し、特定できない（Found は false）</summary>
	[DataMember(Order = 7)]
	public bool Multiple { get; set; }
}

/// <summary>
/// HHTの1行。項目と桁数は VULCAN ファイルレイアウト（TranVulcanHht）に従う。
/// </summary>
[DataContract]
public sealed record class HhtRecord {
	/// <summary>VULCAN区分 1〜12（A〜C は 10〜12）</summary>
	[DataMember(Order = 1)]
	public int Type0 { get; set; }
	/// <summary>端末内の通番 1〜99999</summary>
	[DataMember(Order = 2)]
	public int Serial { get; set; }
	/// <summary>端末内の伝票番号。同じ値の行を1伝票として登録する。端末内で使い回さない（受信済みの判定に使う）</summary>
	[DataMember(Order = 3)]
	public int Slip { get; set; }
	[DataMember(Order = 4)]
	public string DenDay { get; set; } = string.Empty;
	[DataMember(Order = 5)]
	public string Shop { get; set; } = string.Empty;
	[DataMember(Order = 6)]
	public string Tanto { get; set; } = string.Empty;
	/// <summary>0=プロパー/買取 1=セール/委託 2=社販 9=未使用</summary>
	[DataMember(Order = 7)]
	public int HanKubun { get; set; }
	[DataMember(Order = 8)]
	public string DenNo { get; set; } = string.Empty;
	[DataMember(Order = 9)]
	public string Jan1 { get; set; } = string.Empty;
	[DataMember(Order = 10)]
	public string Jan2 { get; set; } = string.Empty;
	[DataMember(Order = 11)]
	public int Su { get; set; }
	[DataMember(Order = 12)]
	public int Tanka { get; set; }
	[DataMember(Order = 13)]
	public string ToriSaki { get; set; } = string.Empty;
	/// <summary>掛率（999.9 を小数点なし5桁）。仕入は発注番号、発注は納品日</summary>
	[DataMember(Order = 14)]
	public string KakeRitsu { get; set; } = string.Empty;
}

/// <summary>データ送信</summary>
[DataContract]
public sealed record class HhtSendRequest {
	[DataMember(Order = 1)]
	public int HhtNo { get; set; }
	/// <summary>端末ごとに一意な識別子。同じHTNOを使う別端末のデータと区別する</summary>
	[DataMember(Order = 2)]
	public string TerminalId { get; set; } = string.Empty;
	[DataMember(Order = 3)]
	public List<HhtRecord> Records { get; set; } = [];
}

/// <summary>送信結果の区分</summary>
[DataContract]
public enum HhtSendResult {
	/// <summary>全行が登録済みになった</summary>
	[EnumMember]
	Ok = 0,
	/// <summary>項目の誤り。1件も登録していない</summary>
	[EnumMember]
	Invalid = 1,
	/// <summary>別の受信済みデータとシリアルが重複。1件も登録していない</summary>
	[EnumMember]
	SerialConflict = 2,
}

/// <summary>送信結果。サーバへの登録が確定しない失敗は RpcException で返る</summary>
[DataContract]
public sealed record class HhtSendReply {
	[DataMember(Order = 1)]
	public HhtSendResult Result { get; set; }
	[DataMember(Order = 2)]
	public string Message { get; set; } = string.Empty;
	/// <summary>今回登録した行数</summary>
	[DataMember(Order = 3)]
	public int Inserted { get; set; }
	/// <summary>以前の送信で登録済みだった行数</summary>
	[DataMember(Order = 4)]
	public int AlreadyReceived { get; set; }
	/// <summary>SerialConflict のとき、重複したシリアル</summary>
	[DataMember(Order = 5)]
	public List<int> ConflictSerials { get; set; } = [];
	/// <summary>SerialConflict のとき、同じHTNO・日付で使用済みのシリアル。採番し直すときに避ける</summary>
	[DataMember(Order = 6)]
	public List<int> UsedSerials { get; set; } = [];
}

/// <summary>
/// Contract:HHTターミナル（WebAssembly）向けのサービス。CvServer が gRPC-Web で公開する。
/// ICoreService の汎用APIをブラウザへ公開しないため、HHTに必要な操作だけを持つ。
/// </summary>
[ServiceContract]
public interface IHhtTerminalService {
	[OperationContract]
	Task<HhtLoginReply> LoginAsync(HhtLoginRequest request, CallContext context = default);
	[OperationContract]
	Task<HhtMasterReply> GetMastersAsync(HhtMasterRequest request, CallContext context = default);
	[OperationContract]
	Task<HhtLastSerialReply> GetLastSerialAsync(HhtLastSerialRequest request, CallContext context = default);
	[OperationContract]
	Task<HhtItemReply> LookupItemAsync(HhtItemRequest request, CallContext context = default);
	[OperationContract]
	Task<HhtSendReply> SendRecordsAsync(HhtSendRequest request, CallContext context = default);
}

/// <summary>
/// HHTの行の検査。端末の登録前とサーバの受信時に同じ規則を使う。
/// 桁数は VULCAN ファイルレイアウト（HhtManualDataReceiveViewModel.ParseRecord）に合わせる。
/// </summary>
public static class HhtRecordRule {
	public const int MinType = 1;
	public const int MaxType = 12;
	/// <summary>客数。商品の明細を持たない</summary>
	public const int TypeKyakusu = 12;
	public const int MaxHhtNo = 999;
	public const int MaxSerial = 99999;
	public const int MaxSu = 99999;
	/// <summary>7桁まで。単価欄へ JAN-8 が流れ込んでも桁数超過で弾く</summary>
	public const int MaxTanka = 9999999;
	public const int MaxSlip = 99999999;
	/// <summary>1回に送信できる行数の上限</summary>
	public const int MaxRecords = 5000;

	/// <returns>誤りの内容。正しければ null</returns>
	public static string? Validate(HhtRecord record) {
		if (record.Type0 is < MinType or > MaxType) return "区分が不正です";
		if (record.Serial is < 1 or > MaxSerial) return "シリアルが不正です";
		if (record.Slip is < 1 or > MaxSlip) return "端末内の伝票番号が不正です";
		if (!IsYmd(record.DenDay)) return "日付が不正です";
		if (record.HanKubun is not (0 or 1 or 2 or 9)) return "販売区分が不正です";
		if (record.Su is < -MaxSu or > MaxSu or 0) return "数量が不正です";
		if (record.Tanka is < 0 or > MaxTanka) return "単価が不正です";
		if (string.IsNullOrWhiteSpace(record.Shop)) return "店舗が未入力です";
		if (record.Type0 != TypeKyakusu && string.IsNullOrWhiteSpace(record.Jan1)) return "JANコードが未入力です";
		return CheckText(record.Shop, 8, "店舗")
			?? CheckText(record.Tanto, 6, "担当者")
			?? CheckText(record.DenNo, 13, "伝票NO")
			?? CheckText(record.Jan1, 13, "JANコード上段")
			?? CheckText(record.Jan2, 13, "JANコード下段")
			?? CheckText(record.ToriSaki, 8, "取引先")
			?? CheckText(record.KakeRitsu, 8, "掛率/発注NO/納品日");
	}

	public static bool IsYmd(string? value) =>
		value is { Length: 8 }
		&& DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

	private static string? CheckText(string? value, int maxLength, string label) {
		if (value == null) return null;
		if (value.Length > maxLength) return $"{label}の桁数が超過しています（最大{maxLength}桁）";
		return value.Any(c => c is < ' ' or > '~') ? $"{label}に使えない文字があります" : null;
	}
}
