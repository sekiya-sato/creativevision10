using CvHhtWasm.Services;
using ZXing;

namespace TestHht;

[TestClass]
public class BarcodeDecoderTests {
	/// <summary>バーコードを、照明むら・ノイズ・傾きのあるカメラ画像に近い形で描く。</summary>
	private static byte[] Draw(string code, BarcodeFormat format, int width, int height, double module, double slope) {
		var matrix = new MultiFormatWriter().encode(code, format, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });
		var random = new Random(1);
		var gray = new byte[width * height];
		var left = (width - matrix.Width * module) / 2;
		for (var y = 0; y < height; y++) {
			for (var x = 0; x < width; x++) {
				double sum = 0;
				for (var s = 0; s < 4; s++) {
					var column = (int)Math.Floor((x + s / 4.0 - left - y * slope) / module);
					sum += column >= 0 && column < matrix.Width && y > height / 6 && y < height * 5 / 6 && matrix[column, 0] ? 50 : 200;
				}
				gray[y * width + x] = (byte)Math.Clamp(sum / 4 + x * 40.0 / width + random.Next(-12, 13), 0, 255);
			}
		}
		return gray;
	}

	[TestMethod]
	[DataRow("4901234567894", BarcodeFormat.EAN_13)]
	[DataRow("2901990010000", BarcodeFormat.EAN_13)]
	[DataRow("49012347", BarcodeFormat.EAN_8)]
	[DataRow("ABC-12345", BarcodeFormat.CODE_128)]
	[DataRow("SHOP0001", BarcodeFormat.CODE_39)]
	public void 商品とコードのバーコードを読む(string code, BarcodeFormat format) {
		if (format == BarcodeFormat.EAN_13) code = WithCheckDigit(code[..12]);
		Assert.AreEqual(code, new BarcodeDecoder().Decode(Draw(code, format, 1000, 300, 2.6, 0.05), 1000, 300));
	}

	private static string WithCheckDigit(string code) {
		var sum = code.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
		return code + (10 - sum % 10) % 10;
	}

	[TestMethod]
	public void 読めない画像はnull() {
		var decoder = new BarcodeDecoder();
		Assert.IsNull(decoder.Decode([.. Enumerable.Repeat((byte)128, 200 * 100)], 200, 100));
		Assert.IsNull(decoder.Decode(new byte[10], 200, 100));
		Assert.IsNull(decoder.Decode([], 0, 0));
	}

	[TestMethod]
	public void 二回続けて同じ値で確定し_映り続けている間は再登録しない() {
		var filter = new ScanFilter();
		var now = new DateTime(2026, 12, 22);
		DateTime Tick(int ms) => now = now.AddMilliseconds(ms);
		Assert.IsFalse(filter.Accept("A", Tick(100)));
		Assert.IsFalse(filter.Accept("B", Tick(100)), "1回だけの読取りは誤読の可能性がある");
		Assert.IsFalse(filter.Accept("A", Tick(100)));
		Assert.IsTrue(filter.Accept("A", Tick(100)));
		for (var i = 0; i < 30; i++) Assert.IsFalse(filter.Accept(i % 3 == 0 ? null : "A", Tick(200)));
		Assert.IsFalse(filter.Accept(null, Tick(1600)));
		Assert.IsFalse(filter.Accept("A", Tick(100)));
		Assert.IsTrue(filter.Accept("A", Tick(100)), "外してから再びかざせば、同じ商品をもう1点登録できる");
	}

	[TestMethod]
	public void 枠に2つ映っていても_照会が長引いても再登録しない() {
		var filter = new ScanFilter();
		var now = new DateTime(2026, 12, 22);
		bool Read(string code) => filter.Accept(code, now = now.AddMilliseconds(100));
		Assert.IsFalse(Read("A"));
		Assert.IsTrue(Read("A"));
		filter.Resume(now = now.AddSeconds(8));
		Assert.IsFalse(Read("A"));
		Assert.IsFalse(Read("A"));
		Assert.IsFalse(Read("B"));
		Assert.IsTrue(Read("B"));
		for (var i = 0; i < 10; i++) Assert.IsFalse(Read(i % 4 < 2 ? "A" : "B"));
	}
}
