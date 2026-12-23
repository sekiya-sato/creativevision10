using CodeShare;

namespace CvHhtWasm.Core;

/// <summary>端末内の保存先（ブラウザでは localStorage）</summary>
public interface IHhtStorage {
	ValueTask<string?> LoadAsync(string key);
	/// <summary>保存できないとき（容量超過など）は例外を投げる</summary>
	ValueTask SaveAsync(string key, string value);
}

/// <summary>未送信の1行</summary>
public sealed class HhtStoredRecord {
	public HhtRecord Record { get; set; } = new();
	public string Name { get; set; } = string.Empty;
	/// <summary>送信を試みて結果が確定していない。サーバに登録済みの可能性があるため訂正・削除させない</summary>
	public bool SendTried { get; set; }
}

/// <summary>端末に保存する状態</summary>
public sealed class HhtState {
	public string TerminalId { get; set; } = string.Empty;
	public int HhtNo { get; set; }
	public int NextSerial { get; set; } = 1;
	public int LastSlip { get; set; }
	public string LastLoginId { get; set; } = string.Empty;
	public string LastTanto { get; set; } = string.Empty;
	public string LastShop { get; set; } = string.Empty;
	/// <summary>自店コード。設定すると、どの業務でも店舗・倉庫の初期値にする。空なら前回の店舗を使う</summary>
	public string OwnShop { get; set; } = string.Empty;
	/// <summary>2段バーコード（上段・下段）を読むか</summary>
	public bool TwoStage { get; set; }
	public bool Continuous { get; set; }
	/// <summary>数量のマイナス入力を許可するか</summary>
	public bool AllowMinus { get; set; } = true;
	public List<HhtStoredRecord> Records { get; set; } = [];
	/// <summary>前回送信済みのデータ。強制再送信のために、次の登録を始めるまで残す</summary>
	public List<HhtStoredRecord> Sent { get; set; } = [];
	/// <summary>前回送信した日時（表示用）</summary>
	public string SentAt { get; set; } = string.Empty;
	/// <summary>前回送信したときのHTNO。その後HTNOを変えても、再送信は元の番号で行う</summary>
	public int SentHhtNo { get; set; }
}
