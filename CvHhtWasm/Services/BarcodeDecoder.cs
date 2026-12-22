using ZXing;
using ZXing.Common;

namespace CvHhtWasm.Services;

/// <summary>
/// カメラ映像の1コマ（8bitグレースケール）から1次元バーコードを読む。
/// iPhone の Safari には標準の BarcodeDetector が無いため、全機種で同じ解読器を使う。
/// </summary>
public sealed class BarcodeDecoder {
	private readonly MultiFormatReader _reader = new() {
		Hints = new Dictionary<DecodeHintType, object> {
			[DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> {
				BarcodeFormat.EAN_13, BarcodeFormat.EAN_8, BarcodeFormat.CODE_128, BarcodeFormat.CODE_39, BarcodeFormat.CODABAR,
			},
		},
	};

	public string? Decode(byte[] gray, int width, int height) {
		if (width <= 0 || height <= 0 || gray.Length != width * height) return null;
		var source = new PlanarYUVLuminanceSource(gray, width, height, 0, 0, width, height, false);
		return _reader.decodeWithState(new BinaryBitmap(new GlobalHistogramBinarizer(source)))?.Text;
	}
}

/// <summary>
/// 連続するコマの読取り結果から、1回のスキャンとして扱うものを決める。
/// 誤読を防ぐため2回続けて同じ値で確定し、同じバーコードが映り続けている間は再度確定しない。
/// </summary>
public sealed class ScanFilter {
	/// <summary>読めないコマが混じっても、同じバーコードが映り続けているとみなす時間</summary>
	private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(1.5);
	private readonly Dictionary<string, DateTime> _held = [];
	private string? _candidate;

	public bool Accept(string? code, DateTime now) {
		foreach (var expired in _held.Where(x => now - x.Value > HoldTime).Select(x => x.Key).ToList()) _held.Remove(expired);
		if (string.IsNullOrEmpty(code)) return false;
		if (_held.ContainsKey(code)) {
			_held[code] = now;
			return false;
		}
		if (code != _candidate) {
			_candidate = code;
			return false;
		}
		_candidate = null;
		_held[code] = now;
		return true;
	}

	/// <summary>登録処理の間はコマを見ていないので、終わった時点から数え直す。</summary>
	public void Resume(DateTime now) {
		foreach (var code in _held.Keys.ToList()) _held[code] = now;
	}
}
