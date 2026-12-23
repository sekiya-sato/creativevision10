using CodeShare;
using CvHhtWasm.Core;
using Grpc.Core;
using ProtoBuf.Grpc;

namespace TestHht;

[TestClass]
public class HhtTerminalTests {
	private const string Jan = "4901234567894";
	private const string Jan2 = "4901234567900";

	private sealed class MemoryStorage : IHhtStorage {
		public Dictionary<string, string> Values { get; } = [];
		public bool Full { get; set; }
		public ValueTask<string?> LoadAsync(string key) => new(Values.GetValueOrDefault(key));
		public ValueTask SaveAsync(string key, string value) {
			if (Full) throw new InvalidOperationException("QuotaExceeded");
			Values[key] = value;
			return default;
		}
	}

	private sealed class FakeService : IHhtTerminalService {
		public StatusCode? LookupError { get; set; }
		public TaskCompletionSource? LookupGate { get; set; }
		public int LastSerial { get; set; }
		public int LoginResult { get; set; }
		public Func<HhtSendRequest, HhtSendReply> OnSend { get; set; } = x => new HhtSendReply { Inserted = x.Records.Count };
		public List<HhtSendRequest> Sent { get; } = [];

		public Task<HhtLoginReply> LoginAsync(HhtLoginRequest request, CallContext context = default) => Task.FromResult(new HhtLoginReply { Result = LoginResult, Token = "t" });
		public Task<HhtLastSerialReply> GetLastSerialAsync(HhtLastSerialRequest request, CallContext context = default) => Task.FromResult(new HhtLastSerialReply { LastSerial = LastSerial });
		public Task<HhtMasterReply> GetMastersAsync(HhtMasterRequest request, CallContext context = default) => Task.FromResult(new HhtMasterReply {
			Items = [
				new() { Kubun = "TAN", Code = "000012", Name = "担当A" },
				new() { Kubun = "SOK", Code = "0001", Name = "本店" }, new() { Kubun = "SOK", Code = "0002", Name = "支店" },
				new() { Kubun = "SOK", Code = "03", Name = "倉庫03" }, new() { Kubun = "SOK", Code = "003", Name = "倉庫003" },
				new() { Kubun = "TOK", Code = "9001", Name = "得意先A" }, new() { Kubun = "SIR", Code = "501", Name = "仕入先A" },
			],
		});

		public async Task<HhtItemReply> LookupItemAsync(HhtItemRequest request, CallContext context = default) {
			if (LookupGate != null) await LookupGate.Task;
			if (LookupError is { } code) throw new RpcException(new Status(code, ""));
			return request.Barcode is Jan or Jan2 ? new HhtItemReply { Found = true, ProductName = "シャツ", UnitPrice = 1990 } : new HhtItemReply();
		}

		public Task<HhtSendReply> SendRecordsAsync(HhtSendRequest request, CallContext context = default) {
			Sent.Add(request with { Records = [.. request.Records.Select(x => x with { })] });
			return Task.FromResult(OnSend(request));
		}
	}

	private readonly FakeService _service = new();
	private readonly MemoryStorage _storage = new();

	private async Task<HhtTerminal> StartAsync(bool login = true) {
		var t = new HhtTerminal(_service, _storage);
		await t.InitAsync();
		if (login) await t.LoginAsync("user", "pass", "7");
		return t;
	}

	private static async Task TypeAsync(HhtTerminal t, string text) {
		foreach (var c in text) await t.PressAsync(HhtKey.Char, c);
		await t.PressAsync(HhtKey.Enter);
	}

	/// <summary>店頭売上の明細まで進む</summary>
	private async Task<HhtTerminal> StartSaleAsync() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '1');
		await TypeAsync(t, "1");
		await TypeAsync(t, "12");
		await TypeAsync(t, "");
		await TypeAsync(t, "");
		Assert.AreEqual(HhtPage.Detail, t.Page, t.Message);
		return t;
	}

	private static async Task AddAsync(HhtTerminal t, string su = "", string tanka = "") {
		await t.ScanAsync(Jan);
		await TypeAsync(t, su);
		await TypeAsync(t, tanka);
	}

	private static async Task MenuAsync(HhtTerminal t, char key, int page = 1) {
		for (var i = 0; t.Page != HhtPage.Menu && i < 5; i++) await t.PressAsync(HhtKey.F4);
		Assert.AreEqual(HhtPage.Menu, t.Page, t.Message);
		if (t.MenuPage != page - 1) await t.PressAsync(HhtKey.F6);
		await t.PressAsync(HhtKey.Char, key);
	}

	/// <summary>見出しを順に埋めて明細（客数はメニュー）まで進む</summary>
	private static async Task FillHeaderAsync(HhtTerminal t, string denNo = "") {
		for (var i = 0; t.Page == HhtPage.Header && i < 10; i++) {
			await TypeAsync(t, t.CurrentField.Id switch {
				HhtField.Tanto => "12",
				HhtField.Shop => "0001",
				HhtField.Kyakusu => "5",
				HhtField.ToriSaki => t.CurrentField.Masters[0] switch { "SOK" => "0002", "SIR" => "501", _ => "9001" },
				HhtField.DenNo or HhtField.Tana => denNo,
				_ => "",
			});
			Assert.IsFalse(t.IsError, $"{t.Type.Name}: {t.Message}");
		}
	}

	private static async Task SendAsync(HhtTerminal t) {
		while (t.Page != HhtPage.Menu) await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.F1);
		await t.PressAsync(HhtKey.Enter);
	}

	[TestMethod]
	public async Task 店頭売上_入力して送信する() {
		_service.LastSerial = 40;
		var t = await StartSaleAsync();
		await AddAsync(t);
		await AddAsync(t, "3", "1500");
		await AddAsync(t, "-2");
		await SendAsync(t);

		var records = _service.Sent.Single().Records;
		CollectionAssert.AreEqual(new[] { 41, 42, 43 }, records.Select(x => x.Serial).ToArray());
		CollectionAssert.AreEqual(new[] { 1, 3, -2 }, records.Select(x => x.Su).ToArray());
		CollectionAssert.AreEqual(new[] { 1990, 1500, 1990 }, records.Select(x => x.Tanka).ToArray());
		Assert.IsTrue(records.All(x => x is { Type0: 1, HanKubun: 0, Shop: "0001", Tanto: "000012", Jan1: Jan }));
		Assert.IsEmpty(t.State.Records);
		Assert.AreEqual(44, t.State.NextSerial);
	}

	[TestMethod]
	public async Task 数量欄に流れ込んだバーコードは_先頭桁だけ採用せず捨てる() {
		var t = await StartSaleAsync();
		await t.ScanAsync(Jan);
		await TypeAsync(t, Jan2);
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(HhtStage.Su, t.Stage);
		Assert.AreEqual(string.Empty, t.Buffer);
		await t.ScanAsync(Jan2);
		Assert.IsTrue(t.IsError);
		Assert.IsEmpty(t.State.Records);
	}

	[TestMethod]
	public async Task 照会中に届いたスキャンは_順番に処理する() {
		var t = await StartSaleAsync();
		await t.PressAsync(HhtKey.F1);
		_service.LookupGate = new TaskCompletionSource();
		var first = t.ScanAsync(Jan);
		var second = t.ScanAsync(Jan2);
		Assert.IsTrue(t.Busy);
		_service.LookupGate.SetResult();
		await Task.WhenAll(first, second);
		CollectionAssert.AreEqual(new[] { Jan, Jan2 }, t.State.Records.Select(x => x.Record.Jan1).ToArray());
		Assert.IsFalse(t.Busy);
	}

	[TestMethod]
	public async Task 未登録は拒否し_通信不可は未照合で登録できる() {
		var t = await StartSaleAsync();
		await t.ScanAsync("4900000000000");
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(HhtStage.Jan1, t.Stage);

		_service.LookupError = StatusCode.Unavailable;
		await t.ScanAsync(Jan2);
		await TypeAsync(t, "2");
		await TypeAsync(t, "");
		Assert.IsTrue(t.IsError, "単価不明のまま登録しない");
		await TypeAsync(t, "800");
		Assert.AreEqual(800, t.State.Records.Single().Record.Tanka);
	}

	[TestMethod]
	public async Task 認証切れ_入力済みを残し再ログインで続けられる() {
		var t = await StartSaleAsync();
		await AddAsync(t);
		_service.LookupError = StatusCode.Unauthenticated;
		await t.ScanAsync(Jan2);
		Assert.AreEqual(HhtPage.Login, t.Page);

		_service.LookupError = null;
		await t.LoginAsync("user", "pass", "8");
		Assert.IsTrue(t.IsError, "未送信がある間はHTNOを変えられない");
		await t.LoginAsync("user", "pass", "7");
		Assert.AreEqual(HhtPage.Detail, t.Page);
		await AddAsync(t);
		Assert.HasCount(2, t.SlipRecords.ToList());
	}

	[TestMethod]
	public async Task 応答不明_訂正させず同じ内容で再送する() {
		var t = await StartSaleAsync();
		await AddAsync(t);
		_service.OnSend = _ => throw new RpcException(new Status(StatusCode.Unavailable, ""));
		await SendAsync(t);
		Assert.IsTrue(t.IsError);
		Assert.IsTrue(t.State.Records.Single().SendTried);

		// 再起動しても「結果未確定」は残る
		t = await StartAsync();
		await t.PressAsync(HhtKey.F2);
		await t.PressAsync(HhtKey.F1);
		await t.PressAsync(HhtKey.Enter);
		Assert.HasCount(1, t.State.Records);

		_service.OnSend = _ => new HhtSendReply { AlreadyReceived = 1 };
		await SendAsync(t);
		Assert.IsEmpty(t.State.Records);
		Assert.AreEqual(_service.Sent[0].Records[0], _service.Sent[1].Records[0]);
		Assert.AreEqual(_service.Sent[0].TerminalId, _service.Sent[1].TerminalId);
	}

	[TestMethod]
	public async Task シリアル重複_重なった行だけ採番し直し他と重ねない() {
		var t = await StartSaleAsync();
		for (var i = 0; i < 4; i++) await AddAsync(t);
		_service.OnSend = _ => new HhtSendReply { Result = HhtSendResult.SerialConflict, ConflictSerials = [1], UsedSerials = [1, 5, 6] };
		await SendAsync(t);
		CollectionAssert.AreEqual(new[] { 7, 2, 3, 4 }, t.State.Records.Select(x => x.Record.Serial).ToArray());
		Assert.IsTrue(t.State.Records.All(x => !x.SendTried));

		// 次の番号が手元の行と重なる状態からでも、空いている番号を使う
		t.State.NextSerial = 2;
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.Char, '1');
		await TypeAsync(t, "");
		for (var i = t.FieldIndex; t.Page == HhtPage.Header && i < 10; i++) await TypeAsync(t, "");
		await AddAsync(t);
		Assert.AreEqual(5, t.State.Records[^1].Record.Serial);
	}

	[TestMethod]
	public async Task 同じHTNOで再ログインしても_番号を戻さない() {
		_service.LastSerial = 40;
		var t = await StartSaleAsync();
		await AddAsync(t);
		await SendAsync(t);
		Assert.AreEqual(HhtPage.Menu, t.Page);
		_service.LastSerial = 5; // 同じHTNOの別端末が後から送った
		var again = await StartAsync();
		Assert.AreEqual(42, again.State.NextSerial);
	}

	[TestMethod]
	public async Task 保存できないときは_登録しない() {
		var t = await StartSaleAsync();
		await t.ScanAsync(Jan);
		await TypeAsync(t, "");
		_storage.Full = true;
		await TypeAsync(t, "");
		Assert.IsTrue(t.IsError);
		Assert.IsEmpty(t.State.Records);
		Assert.AreEqual(1, t.State.NextSerial);
		_storage.Full = false;
		await TypeAsync(t, "");
		Assert.HasCount(1, t.State.Records);
	}

	[TestMethod]
	public async Task 一覧_確認してから削除する() {
		var t = await StartSaleAsync();
		await AddAsync(t);
		await AddAsync(t, "5");
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.F2);
		await t.PressAsync(HhtKey.F1);
		await t.PressAsync(HhtKey.Escape);
		Assert.HasCount(2, t.State.Records);
		await t.PressAsync(HhtKey.F1);
		await t.PressAsync(HhtKey.Enter);
		Assert.AreEqual(1, t.State.Records.Single().Record.Su);
		await t.PressAsync(HhtKey.Escape);
		Assert.AreEqual(HhtPage.Menu, t.Page);
	}

	[TestMethod]
	public async Task 卸売_掛率から単価を求め前0付きで送る() {
		var t = await StartAsync();
		await MenuAsync(t, '1', page: 2);
		await TypeAsync(t, "0002");
		await TypeAsync(t, "12");
		await TypeAsync(t, "9001");
		await TypeAsync(t, "65.5");
		await TypeAsync(t, "0");
		Assert.IsTrue(t.IsError, "卸売の区分は 1:プロパー 2:セール");
		await TypeAsync(t, "2");
		await TypeAsync(t, "123");
		await t.ScanAsync(Jan);
		await TypeAsync(t, "");
		await TypeAsync(t, "");
		var record = t.State.Records.Single().Record;
		Assert.AreEqual(1303, record.Tanka, "1990×65.5%=1303.45");
		Assert.AreEqual("00655", record.KakeRitsu);
		Assert.AreEqual("00000123", record.DenNo);
		Assert.AreEqual("9001", record.ToriSaki);
		Assert.AreEqual(1, record.HanKubun);
	}

	[TestMethod]
	public async Task 客数_明細なしで1行登録する() {
		var t = await StartAsync();
		await MenuAsync(t, '6', page: 2);
		await TypeAsync(t, "0001");
		await TypeAsync(t, "12");
		await TypeAsync(t, "0");
		Assert.IsTrue(t.IsError);
		await TypeAsync(t, "35");
		var record = t.State.Records.Single().Record;
		Assert.AreEqual((12, "00000035", 9, ""), (record.Type0, record.DenNo, record.HanKubun, record.Jan1));
		Assert.AreEqual(HhtPage.Menu, t.Page);

		await MenuAsync(t, '6', page: 2);
		await TypeAsync(t, "5");
		Assert.Contains("累計 40人", t.Message);
	}

	[TestMethod]
	public async Task 移動_同じ倉庫とあいまいなコードを拒否する() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '9');
		await TypeAsync(t, "0003");
		Assert.IsTrue(t.IsError);
		Assert.Contains("複数", t.Message);
		await TypeAsync(t, "03");
		await TypeAsync(t, "12");
		await TypeAsync(t, "03");
		await TypeAsync(t, "");
		await TypeAsync(t, "");
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(HhtPage.Header, t.Page);
		await t.SelectAsync(3);
		await TypeAsync(t, "003");
		await TypeAsync(t, "");
		await TypeAsync(t, "");
		await t.ScanAsync(Jan);
		await TypeAsync(t, "2");
		Assert.AreEqual(("03", "003", 1990), (t.State.Records[0].Record.Shop, t.State.Records[0].Record.ToriSaki, t.State.Records[0].Record.Tanka));
		Assert.AreEqual((11, 9), (t.State.Records[0].Record.Type0, t.State.Records[0].Record.HanKubun), "移動に買取・委託の区分は無い");
	}

	[TestMethod]
	public async Task 二段バーコード_上段と下段を分けて登録する() {
		var t = await StartSaleAsync();
		t.State.TwoStage = true;
		await t.ScanAsync(Jan);
		Assert.AreEqual(HhtStage.Jan2, t.Stage);
		await t.ScanAsync("2901990010000");
		await TypeAsync(t, "");
		await TypeAsync(t, "");
		Assert.AreEqual((Jan, "2901990010000"), (t.State.Records[0].Record.Jan1, t.State.Records[0].Record.Jan2));
	}

	[TestMethod]
	public async Task 次伝票_見出しを引き継ぎ伝票を分ける() {
		var t = await StartSaleAsync();
		await AddAsync(t);
		await t.PressAsync(HhtKey.F5);
		for (var i = 0; t.Page == HhtPage.Header && i < 10; i++) await TypeAsync(t, "");
		await AddAsync(t);
		Assert.AreNotEqual(t.State.Records[0].Record.Slip, t.State.Records[1].Record.Slip);
		Assert.AreEqual(t.State.Records[0].Record.Shop, t.State.Records[1].Record.Shop);
	}

	[TestMethod]
	public async Task 全12区分_登録した行は共通の検査に通る() {
		var t = await StartAsync();
		for (var page = 1; page <= HhtMenuItem.Pages.Count; page++) {
			foreach (var (key, _, _, type) in HhtMenuItem.Pages[page - 1].Where(x => x.Type != null)) {
				await MenuAsync(t, key, page);
				Assert.AreEqual(type, t.Type);
				await FillHeaderAsync(t);
				if (type!.Type != HhtRecordRule.TypeKyakusu) {
					await t.ScanAsync(Jan);
					await TypeAsync(t, "1");
					if (type.Price != HhtPrice.JodaiFixed) await TypeAsync(t, "100");
				}
				Assert.AreEqual(type.Type, t.State.Records[^1].Record.Type0, t.Message);
				Assert.IsNull(HhtRecordRule.Validate(t.State.Records[^1].Record));
			}
		}
		CollectionAssert.AreEquivalent(Enumerable.Range(1, 12).ToArray(), t.State.Records.Select(x => x.Record.Type0).ToArray());
		Assert.HasCount(12, t.State.Records);
	}

	[TestMethod]
	public async Task 入庫_区分は1から入力し送信値は0から() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '3');
		await TypeAsync(t, "0001");
		await TypeAsync(t, "12");
		await TypeAsync(t, "0002");
		await TypeAsync(t, "");
		Assert.AreEqual(HhtField.HanKubun, t.CurrentField.Id);
		Assert.AreEqual("1 買取", t.DisplayOf(t.CurrentField));
		await TypeAsync(t, "2");
		await TypeAsync(t, "");
		await t.ScanAsync(Jan);
		await TypeAsync(t, "");
		Assert.AreEqual(1, t.State.Records.Single().Record.HanKubun, "委託=1");
	}

	[TestMethod]
	public async Task 売価計算_値引と均一を単価の初期値にする() {
		var t = await StartSaleAsync();
		await t.PressAsync(HhtKey.Escape);
		await t.PressAsync(HhtKey.F3);
		await t.PressAsync(HhtKey.Char, '2');
		await TypeAsync(t, "0");
		Assert.IsTrue(t.IsError);
		await TypeAsync(t, "30");
		Assert.AreEqual("30%OFF", t.CalcText);
		await TypeAsync(t, "");
		await AddAsync(t);
		Assert.AreEqual(1393, t.State.Records[^1].Record.Tanka);

		// 次伝票では引き継ぎ、メニューから入り直すと「なし」に戻る
		await t.PressAsync(HhtKey.F5);
		Assert.AreEqual(HhtCalc.Off, t.Calc);
		await t.PressAsync(HhtKey.F3);
		await t.PressAsync(HhtKey.Char, '3');
		await TypeAsync(t, "1000");
		await FillHeaderAsync(t);
		await AddAsync(t);
		Assert.AreEqual(1000, t.State.Records[^1].Record.Tanka);
		await MenuAsync(t, '1');
		Assert.AreEqual(HhtCalc.None, t.Calc);
	}

	[TestMethod]
	public async Task 売価登録_上代固定の区分でもF2で売価を入れられる() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '7');
		await FillHeaderAsync(t, "12");
		await t.ScanAsync(Jan);
		await t.PressAsync(HhtKey.Char, '4');
		await t.PressAsync(HhtKey.F2);
		Assert.AreEqual(HhtStage.Tanka, t.Stage);
		await TypeAsync(t, "1500");
		Assert.AreEqual((4, 1500), (t.State.Records.Single().Record.Su, t.State.Records.Single().Record.Tanka));
		await t.ScanAsync(Jan);
		await TypeAsync(t, "");
		Assert.AreEqual((1, 1990), (t.State.Records[^1].Record.Su, t.State.Records[^1].Record.Tanka));
		Assert.AreEqual(5, t.TotalSu);
	}

	[TestMethod]
	public async Task 修正削除_同じ棚番の行だけを対象に符号と数量を変える() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '7');
		await FillHeaderAsync(t, "11");
		await t.PressAsync(HhtKey.F3);
		Assert.IsTrue(t.IsError, "登録が無い");
		await AddTanaAsync("7");
		await t.PressAsync(HhtKey.F5);
		await TypeAsync(t, "12");
		await AddTanaAsync("2");
		await AddTanaAsync("3");

		await t.PressAsync(HhtKey.F2);
		Assert.AreEqual((HhtPage.Refer, 3), (t.Page, t.EditRow!.Record.Su));
		await TypeAsync(t, "9");
		Assert.AreEqual(HhtPage.Detail, t.Page);

		await t.PressAsync(HhtKey.F3);
		Assert.HasCount(2, t.EditRows);
		await t.PressAsync(HhtKey.Char, '.');
		await t.PressAsync(HhtKey.Enter);
		await t.PressAsync(HhtKey.Up);
		await TypeAsync(t, "8");
		CollectionAssert.AreEqual(new[] { 7, 8, -3 }, t.State.Records.Select(x => x.Record.Su).ToArray());
		Assert.AreEqual(5, t.TotalSu);

		_storage.Full = true;
		await TypeAsync(t, "6");
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(8, t.EditRow!.Record.Su, "保存できなければ元の数量");
		_storage.Full = false;

		await t.PressAsync(HhtKey.F1);
		await t.PressAsync(HhtKey.Enter);
		CollectionAssert.AreEqual(new[] { 7, -3 }, t.State.Records.Select(x => x.Record.Su).ToArray());
		t.EditRow!.SendTried = true;
		await TypeAsync(t, "1");
		Assert.AreEqual(-3, t.EditRow!.Record.Su, "送信結果が未確定の行は変えない");

		async Task AddTanaAsync(string su) {
			await t.ScanAsync(Jan);
			await TypeAsync(t, su);
		}
	}

	[TestMethod]
	public async Task マイナス禁止の設定では_符号を付けられない() {
		var t = await StartSaleAsync();
		t.State.AllowMinus = false;
		await t.ScanAsync(Jan);
		await t.PressAsync(HhtKey.Char, '-');
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(string.Empty, t.Buffer);
	}

	[TestMethod]
	public async Task 日付6桁と_納品日と棚番の検査() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.Char, '8');
		await t.SelectAsync(0);
		await TypeAsync(t, "261223");
		Assert.AreEqual("20261223", t.ValueOf(HhtField.DenDay));
		await TypeAsync(t, "0001");
		await TypeAsync(t, "12");
		await TypeAsync(t, "501");
		await TypeAsync(t, "261222");
		await TypeAsync(t, "");
		Assert.AreEqual((true, HhtField.NouhinDay), (t.IsError, t.CurrentField.Id));

		await MenuAsync(t, '7');
		await t.SelectAsync(3);
		Assert.AreEqual(HhtField.Tana, t.CurrentField.Id);
		await TypeAsync(t, "99999999");
		Assert.IsTrue(t.IsError);
	}

	[TestMethod]
	public async Task 削除処理_業務と棚番で選び_未確定の行は残す() {
		var t = await StartAsync();
		await MenuAsync(t, '8', page: 2);
		Assert.AreEqual((HhtPage.Menu, true), (t.Page, t.IsError));
		foreach (var tana in new[] { "1", "2" }) {
			await MenuAsync(t, '7');
			await FillHeaderAsync(t, tana);
			await t.ScanAsync(Jan);
			await TypeAsync(t, "");
		}
		await MenuAsync(t, '1');
		await FillHeaderAsync(t);
		await AddAsync(t);
		await AddAsync(t);
		t.State.Records[^1].SendTried = true;

		await MenuAsync(t, '8', page: 2);
		CollectionAssert.AreEqual(new[] { 2, 2, 4 }, t.DeleteItems.Select(x => x.Count).ToArray());
		await t.SelectAsync(1);
		await TypeAsync(t, "2");
		await t.PressAsync(HhtKey.F3);
		Assert.HasCount(4, t.State.Records, "中止");
		await MenuAsync(t, '8', page: 2);
		await t.SelectAsync(1);
		await TypeAsync(t, "2");
		await t.PressAsync(HhtKey.Enter);
		Assert.HasCount(3, t.State.Records);
		Assert.AreEqual("00000001", t.State.Records[0].Record.DenNo);

		await MenuAsync(t, '8', page: 2);
		await t.SelectAsync(2);
		await t.PressAsync(HhtKey.Enter);
		Assert.IsTrue(t.State.Records.Single().SendTried);
	}

	[TestMethod]
	public async Task 強制再送信_同じ内容と番号で送り_次の登録前に確認して消す() {
		var t = await StartSaleAsync();
		await AddAsync(t);
		await SendAsync(t);
		Assert.HasCount(1, t.State.Sent);

		// 再起動してHTNOを変えても、元のHTNOで再送信する
		t = await StartAsync(login: false);
		await t.LoginAsync("user", "pass", "8");
		_service.OnSend = _ => new HhtSendReply { AlreadyReceived = 1 };
		await SendAsync(t);
		Assert.IsFalse(t.IsError, t.Message);
		Assert.AreEqual(_service.Sent[0].Records[0], _service.Sent[1].Records[0]);
		Assert.AreEqual((7, 7), (_service.Sent[0].HhtNo, _service.Sent[1].HhtNo));

		// 番号が重なっても採番し直さない
		_service.OnSend = _ => new HhtSendReply { Result = HhtSendResult.SerialConflict, ConflictSerials = [1], UsedSerials = [1] };
		await SendAsync(t);
		Assert.IsTrue(t.IsError);
		Assert.AreEqual(1, t.State.Sent.Single().Record.Serial);

		await MenuAsync(t, '1');
		Assert.AreEqual(HhtPage.Confirm, t.Page);
		await t.PressAsync(HhtKey.F3);
		Assert.AreEqual((HhtPage.Menu, 1), (t.Page, t.State.Sent.Count));
		await MenuAsync(t, '1');
		await t.PressAsync(HhtKey.Enter);
		Assert.AreEqual((HhtPage.Header, 0), (t.Page, t.State.Sent.Count));
	}

	[TestMethod]
	public async Task マスター受信_確認してから取り直す() {
		var t = await StartAsync();
		await MenuAsync(t, '7', page: 2);
		Assert.AreEqual(HhtPage.Confirm, t.Page);
		await t.PressAsync(HhtKey.Enter);
		Assert.AreEqual(HhtPage.Menu, t.Page);
		Assert.Contains("受信しました", t.Message);
	}

	[TestMethod]
	public async Task 自店コード_再起動後も初期値にし_伝票で変えても戻る() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.Char, '5');
		await TypeAsync(t, "9999");
		Assert.IsTrue(t.IsError, "マスタに無いコードは記憶しない");
		await t.ScanAsync("0002");
		Assert.AreEqual((HhtPage.Settings, "0002 支店"), (t.Page, t.OwnShopText));

		t = await StartAsync();
		await MenuAsync(t, '1');
		Assert.AreEqual("0002", t.ValueOf(HhtField.Shop));
		await t.SelectAsync(1);
		await FillHeaderAsync(t); // 店舗を 0001 に変えて登録する
		await AddAsync(t);
		Assert.AreEqual("0001", t.State.Records.Single().Record.Shop);
		foreach (var key in new[] { '1', '7', '9' }) {
			await MenuAsync(t, key);
			Assert.AreEqual("0002", t.ValueOf(HhtField.Shop), "次の伝票は自店に戻る");
		}

		// 解除すると、前回の店舗を使う従来の動きに戻る
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.Char, '5');
		await t.PressAsync(HhtKey.Back);
		Assert.AreEqual(string.Empty, t.State.OwnShop);
		await MenuAsync(t, '1');
		Assert.AreEqual("0001", t.ValueOf(HhtField.Shop));
	}

	[TestMethod]
	public async Task 自店コード_検索から選べて_見出しの検索と混ざらない() {
		var t = await StartAsync();
		await t.PressAsync(HhtKey.F4);
		await t.PressAsync(HhtKey.Char, '5');
		await t.PressAsync(HhtKey.F2);
		await TypeAsync(t, "0002");
		Assert.AreEqual("0002", t.State.OwnShop);
		await MenuAsync(t, '5');
		await t.SelectAsync(3);
		await t.PressAsync(HhtKey.F2);
		Assert.AreEqual("SIR", t.PickItems.Single().Kubun);
	}
}
