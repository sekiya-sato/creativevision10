using CodeShare;
using Grpc.Core;
using System.Globalization;
using System.Text.Json;

namespace CvHhtWasm.Core;

public enum HhtPage { Login, Menu, Header, Detail, Pick, List, Send, Settings }

public enum HhtKey { Char, Enter, Back, Escape, Up, Down, F1, F2, F3, F4 }

public enum HhtStage { Jan1, Jan2, Su, Tanka }

/// <summary>
/// HHTターミナルの状態遷移。描画とブラウザ機能には依存しない。
/// キーとスキャンは届いた順に1件ずつ処理する（照会中に届いた入力を次の明細へ混ぜないため）。
/// </summary>
public sealed class HhtTerminal(IHhtTerminalService service, IHhtStorage storage) {
	private const string StateKey = "cvhht.state";
	private const string MasterKey = "cvhht.masters";
	private const int JanMinLength = 8;
	private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(8);
	private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);
	/// <summary>行数が多いときもサーバの登録が終わるまで待つ</summary>
	private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(200);

	private readonly Queue<(Func<Task> Action, TaskCompletionSource Done)> _queue = new();
	private readonly Dictionary<HhtItemRequest, HhtItemReply> _items = [];
	private readonly Dictionary<HhtField, string> _values = [];
	private string _token = string.Empty;
	private HhtPage _afterLogin = HhtPage.Menu;
	private HhtPage _listReturn = HhtPage.Menu;
	private bool _overflow;
	private int _slip;
	private string _jan1 = string.Empty;
	private string _jan2 = string.Empty;
	private int _su;

	public event Action? Changed;

	public HhtState State { get; private set; } = new();
	public IReadOnlyList<HhtMasterItem> Masters { get; private set; } = [];
	public HhtPage Page { get; private set; } = HhtPage.Login;
	public string Message { get; private set; } = string.Empty;
	public bool IsError { get; private set; }
	public bool Busy { get; private set; }
	public string Buffer { get; private set; } = string.Empty;
	public HhtTypeDef Type { get; private set; } = HhtTypeDef.All[0];
	public int FieldIndex { get; private set; }
	public HhtStage Stage { get; private set; }
	/// <summary>照会した商品。null は未照会、Found=false は未照合（サーバに届かなかった）</summary>
	public HhtItemReply? Item { get; private set; }
	public int DefaultTanka { get; private set; }
	public int Cursor { get; private set; }
	public bool ConfirmDelete { get; private set; }

	public HhtFieldDef CurrentField => Type.Fields[FieldIndex];
	public string Jan => _jan2.Length > 0 ? $"{_jan1}/{_jan2}" : _jan1;
	public int Su => _su;
	public IEnumerable<HhtStoredRecord> SlipRecords => State.Records.Where(x => x.Record.Slip == _slip);

	/// <summary>バーコードを受け付けられる状態か</summary>
	public bool CanScan => Page switch {
		HhtPage.Header => CurrentField.Scannable,
		HhtPage.Detail => Stage is HhtStage.Jan1 or HhtStage.Jan2,
		_ => false,
	};

	public IReadOnlyList<HhtMasterItem> PickItems => Page != HhtPage.Pick ? [] :
		[.. Masters.Where(x => CurrentField.Masters.Contains(x.Kubun)
			&& (x.Code.Contains(Buffer, StringComparison.OrdinalIgnoreCase) || x.Name.Contains(Buffer, StringComparison.OrdinalIgnoreCase)))];

	#region 入力の受付

	public Task PressAsync(HhtKey key, char value = '\0') => EnqueueAsync(() => HandleKeyAsync(key, value));

	/// <summary>バーコードを1件受け付ける。コードを1文字ずつではなく1回の入力として扱う。</summary>
	public Task ScanAsync(string code) => EnqueueAsync(() => HandleScanAsync(code.Trim()));

	public Task LoginAsync(string loginId, string password, string hhtNo) => EnqueueAsync(() => HandleLoginAsync(loginId.Trim(), password, hhtNo.Trim()));

	/// <summary>一覧・メニューの行を直接選ぶ（タップ）</summary>
	public Task SelectAsync(int index) => EnqueueAsync(() => {
		switch (Page) {
			case HhtPage.Menu:
				BeginSlip(HhtTypeDef.All[index], keepHeader: false);
				break;
			case HhtPage.Header:
				MoveField(index);
				break;
			case HhtPage.Pick:
				Cursor = index;
				return HandleKeyAsync(HhtKey.Enter, '\0');
			case HhtPage.List:
				Cursor = index;
				ConfirmDelete = false;
				break;
		}
		return Task.CompletedTask;
	});

	/// <summary>カメラを開始できない理由を表示する</summary>
	public void ReportCameraError(string message) {
		Fail(message);
		Changed?.Invoke();
	}

	public async Task InitAsync() {
		if (await storage.LoadAsync(StateKey) is { Length: > 0 } state) {
			State = JsonSerializer.Deserialize<HhtState>(state) ?? new HhtState();
		}
		if (await storage.LoadAsync(MasterKey) is { Length: > 0 } masters) {
			Masters = JsonSerializer.Deserialize<List<HhtMasterItem>>(masters) ?? [];
		}
		if (State.TerminalId.Length == 0) {
			State.TerminalId = Guid.NewGuid().ToString("N")[..12];
			await SaveStateAsync();
		}
		Info(State.Records.Count > 0 ? $"未送信データが{State.Records.Count}件あります" : "ログインしてください");
		Changed?.Invoke();
	}

	private async Task EnqueueAsync(Func<Task> action) {
		var done = new TaskCompletionSource();
		_queue.Enqueue((action, done));
		if (Busy) {
			await done.Task;
			return;
		}
		Busy = true;
		try {
			while (_queue.TryDequeue(out var next)) {
				try {
					var running = next.Action();
					if (!running.IsCompleted) Changed?.Invoke();
					await running;
				}
				catch (Exception ex) {
					Fail($"処理に失敗しました: {ex.Message}");
				}
				next.Done.SetResult();
			}
		}
		finally {
			Busy = false;
			Changed?.Invoke();
		}
	}

	private async Task HandleScanAsync(string code) {
		if (!CanScan) {
			Fail(Page == HhtPage.Detail ? "数量・単価を確定してください" : "ここではスキャンできません");
			return;
		}
		ClearBuffer();
		foreach (var c in code) Append(c);
		await HandleKeyAsync(HhtKey.Enter, '\0');
	}

	private Task HandleKeyAsync(HhtKey key, char value) => Page switch {
		HhtPage.Menu => Sync(() => OnMenuKey(key, value)),
		HhtPage.Header => OnHeaderKeyAsync(key, value),
		HhtPage.Detail => OnDetailKeyAsync(key, value),
		HhtPage.Pick => Sync(() => OnPickKey(key, value)),
		HhtPage.List => OnListKeyAsync(key),
		HhtPage.Send => OnSendKeyAsync(key),
		HhtPage.Settings => OnSettingsKeyAsync(key, value),
		_ => Task.CompletedTask,
	};

	private static Task Sync(Action action) {
		action();
		return Task.CompletedTask;
	}

	private void Append(char value) {
		if (value is < ' ' or > '~') return;
		var maxLength = Page switch {
			HhtPage.Header => CurrentField.MaxLength,
			HhtPage.Detail => Stage switch { HhtStage.Su => 5, HhtStage.Tanka => 7, _ => 13 },
			_ => 20,
		};
		// 桁あふれを切り捨てると、数量欄へ流れ込んだバーコードの先頭が数量になってしまう。確定時に全体を捨てる
		if (Buffer.TrimStart('-').Length >= maxLength) _overflow = true;
		else Buffer += value;
	}

	private void ClearBuffer() {
		Buffer = string.Empty;
		_overflow = false;
	}

	/// <summary>確定する入力を取り出す。桁あふれしていれば捨てて null を返す。</summary>
	private string? TakeBuffer() {
		var value = Buffer.Trim();
		var overflow = _overflow;
		ClearBuffer();
		if (!overflow) return value;
		Fail("桁数が超過しています。入力し直してください");
		return null;
	}

	private void Info(string message) {
		Message = message;
		IsError = false;
	}

	private void Fail(string message) {
		Message = message;
		IsError = true;
	}

	private void Go(HhtPage page, string message = "") {
		Page = page;
		Cursor = 0;
		ConfirmDelete = false;
		ClearBuffer();
		Info(message);
	}

	#endregion

	#region ログイン・設定

	private CallOptions Options(TimeSpan timeout) => new(
		new Metadata { { "Authorization", $"Bearer {_token}" } }, deadline: DateTime.UtcNow + timeout);

	private async Task HandleLoginAsync(string loginId, string password, string hhtNoText) {
		if (!int.TryParse(hhtNoText, NumberStyles.None, CultureInfo.InvariantCulture, out var hhtNo) || hhtNo is < 1 or > HhtRecordRule.MaxHhtNo) {
			Fail("HTNOは1～999で入力してください");
			return;
		}
		if (State.Records.Count > 0 && State.HhtNo != hhtNo) {
			Fail($"HTNO {State.HhtNo:D3} の未送信データがあります。送信するまで変更できません");
			return;
		}
		if (loginId.Length == 0 || password.Length == 0) {
			Fail("ログインIDとパスワードを入力してください");
			return;
		}
		var numberChanged = State.HhtNo != hhtNo;
		try {
			var reply = await service.LoginAsync(new HhtLoginRequest { LoginId = loginId, Password = password }, new CallOptions(deadline: DateTime.UtcNow + LoadTimeout));
			if (reply.Result != 0) {
				Fail(reply.Result == -2 ? "有効期限切れか、社員が割り当てられていません" : "ログインできません");
				return;
			}
			_token = reply.Token;
			State.LastLoginId = loginId;
			await LoadMastersAsync();
			// 初めて使うHTNOは受信済みの続きから始める。使用中のHTNOでは番号を戻さない
			if (numberChanged) {
				var last = (await service.GetLastSerialAsync(new HhtLastSerialRequest { HhtNo = hhtNo }, Options(LoadTimeout))).LastSerial;
				State.NextSerial = last > 0 ? NextOf(last) : 1;
				State.HhtNo = hhtNo;
			}
			await SaveStateAsync();
		}
		catch (RpcException ex) {
			// サーバのログイン回数制限（HTTP 429）は、gRPC では Unavailable になる
			Fail(ex.StatusCode == StatusCode.Unauthenticated ? "ログインできません"
				: ex.Status.Detail.Contains("429") ? "ログインの回数が多すぎます。1分待ってください"
				: "サーバに接続できません");
			return;
		}
		var page = _afterLogin;
		_afterLogin = HhtPage.Menu;
		Go(page, page == HhtPage.Menu ? "メニューを選択してください" : "続けて入力できます");
	}

	private async Task LoadMastersAsync() {
		var items = (await service.GetMastersAsync(new HhtMasterRequest(), Options(LoadTimeout))).Items;
		Masters = items;
		try {
			await storage.SaveAsync(MasterKey, JsonSerializer.Serialize(items));
		}
		catch (Exception) {
			// 次の起動でもログイン時に取り直す。保存できなくても送信はできるようにする
		}
		_items.Clear();
	}

	/// <summary>認証切れ。入力中の内容と未送信データを残してログインへ戻る。</summary>
	private void RequireLogin() {
		_token = string.Empty;
		_afterLogin = Page == HhtPage.Settings ? HhtPage.Menu : Page;
		Page = HhtPage.Login;
		ClearBuffer();
		Fail("ログインの期限が切れました。ログインし直してください");
	}

	private async Task OnSettingsKeyAsync(HhtKey key, char value) {
		if (key == HhtKey.Escape) {
			Go(HhtPage.Menu);
			return;
		}
		switch (key == HhtKey.Char ? value : '\0') {
			case '1':
				State.TwoStage = !State.TwoStage;
				await SaveStateAsync();
				Info(State.TwoStage ? "2段バーコードを読みます" : "1段バーコードを読みます");
				break;
			case '2':
				try {
					await LoadMastersAsync();
					Info($"マスタを{Masters.Count}件取得しました");
				}
				catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated) {
					RequireLogin();
				}
				catch (RpcException) {
					Fail("マスタを取得できません");
				}
				break;
			case '3':
				_token = string.Empty;
				Go(HhtPage.Login, "ログアウトしました");
				break;
		}
	}

	private async Task SaveStateAsync() => await storage.SaveAsync(StateKey, JsonSerializer.Serialize(State));

	private static int NextOf(int serial) => serial >= HhtRecordRule.MaxSerial ? 1 : serial + 1;

	#endregion

	#region メニュー・見出し

	private void OnMenuKey(HhtKey key, char value) {
		switch (key) {
			case HhtKey.Up:
				Cursor = Math.Max(0, Cursor - 1);
				break;
			case HhtKey.Down:
				Cursor = Math.Min(HhtTypeDef.All.Count - 1, Cursor + 1);
				break;
			case HhtKey.Enter:
				BeginSlip(HhtTypeDef.All[Cursor], keepHeader: false);
				break;
			case HhtKey.F1:
				GoSend();
				break;
			case HhtKey.F2:
				GoList();
				break;
			case HhtKey.F4:
				Go(HhtPage.Settings, "番号を選択してください");
				break;
			case HhtKey.Char when HhtTypeDef.All.FirstOrDefault(x => x.Key == char.ToUpperInvariant(value)) is { } type:
				BeginSlip(type, keepHeader: false);
				break;
		}
	}

	private void BeginSlip(HhtTypeDef type, bool keepHeader) {
		Type = type;
		_slip = ++State.LastSlip;
		if (keepHeader) {
			foreach (var field in (HhtField[])[HhtField.DenNo, HhtField.Customer, HhtField.Tana, HhtField.HachuNo, HhtField.Kyakusu]) _values.Remove(field);
		}
		else {
			_values.Clear();
			_values[HhtField.DenDay] = DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
			_values[HhtField.HanKubun] = "0";
			foreach (var (field, code) in new[] { (HhtField.Tanto, State.LastTanto), (HhtField.Shop, State.LastShop) }) {
				var def = type.Fields.First(x => x.Id == field);
				if (FindMaster(def, code, out _) is { } item) _values[field] = item.Code;
			}
		}
		Go(HhtPage.Header);
		MoveField(Math.Max(0, Array.FindIndex(type.Fields, x => ValueOf(x.Id).Length == 0)));
	}

	public string ValueOf(HhtField field) => _values.GetValueOrDefault(field, string.Empty);

	/// <summary>画面に出す値。コードには名称を付ける。</summary>
	public string DisplayOf(HhtFieldDef field) {
		var value = ValueOf(field.Id);
		if (value.Length == 0) return string.Empty;
		if (field.Masters.Length > 0) return $"{value} {Masters.FirstOrDefault(x => x.Code == value && field.Masters.Contains(x.Kubun))?.Name}";
		return field.Id switch {
			HhtField.DenDay or HhtField.NouhinDay => $"{value[..4]}/{value[4..6]}/{value[6..]}",
			HhtField.HanKubun => $"{value} {Type.KubunNames[value[0] - '0']}",
			HhtField.Rate => (int.Parse(value, CultureInfo.InvariantCulture) / 10m).ToString("0.0", CultureInfo.InvariantCulture),
			_ => value,
		};
	}

	private void MoveField(int index) {
		FieldIndex = Math.Clamp(index, 0, Type.Fields.Length - 1);
		ClearBuffer();
		Info(CurrentField.Id switch {
			HhtField.HanKubun => string.Join(" ", Type.KubunNames.Select((name, i) => $"{i}:{name}")),
			HhtField.DenDay or HhtField.NouhinDay => $"{CurrentField.Label}を年月日8桁で入力",
			HhtField.Rate => "掛率を入力（例 65.0）",
			_ => $"{CurrentField.Label}を入力{(CurrentField.Required ? "" : "（省略可）")}",
		});
	}

	private async Task OnHeaderKeyAsync(HhtKey key, char value) {
		switch (key) {
			case HhtKey.Char when !CurrentField.Numeric || char.IsAsciiDigit(value) || (value == '.' && CurrentField.Id == HhtField.Rate):
				Append(value);
				break;
			case HhtKey.Back when Buffer.Length > 0:
				Buffer = Buffer[..^1];
				_overflow = false;
				break;
			case HhtKey.Back:
				_values.Remove(CurrentField.Id);
				break;
			case HhtKey.Up:
				MoveField(FieldIndex - 1);
				break;
			case HhtKey.Down:
				MoveField(FieldIndex + 1);
				break;
			case HhtKey.F2 when CurrentField.Masters.Length > 0:
				Go(HhtPage.Pick, "コードか名称で絞り込み");
				break;
			case HhtKey.Escape when Buffer.Length > 0:
				ClearBuffer();
				break;
			case HhtKey.Escape or HhtKey.F4:
				Go(HhtPage.Menu);
				break;
			case HhtKey.Enter:
				if (TakeBuffer() is not string input) return;
				if (input.Length > 0 && SetField(CurrentField, input) is string error) {
					Fail(error);
					return;
				}
				await NextFieldAsync();
				break;
		}
	}

	private async Task NextFieldAsync() {
		if (CurrentField.Required && ValueOf(CurrentField.Id).Length == 0) {
			Fail($"{CurrentField.Label}を入力してください");
			return;
		}
		if (FieldIndex < Type.Fields.Length - 1) {
			MoveField(FieldIndex + 1);
			return;
		}
		var missing = Array.FindIndex(Type.Fields, x => x.Required && ValueOf(x.Id).Length == 0);
		if (missing >= 0) {
			MoveField(missing);
			Fail($"{CurrentField.Label}を入力してください");
			return;
		}
		if (Type.Fields.Any(x => x.Id == HhtField.ToriSaki && x.Masters.Contains("SOK")) && ValueOf(HhtField.ToriSaki) == ValueOf(HhtField.Shop)) {
			Fail("移動元と移動先が同じです");
			return;
		}
		State.LastTanto = ValueOf(HhtField.Tanto);
		State.LastShop = ValueOf(HhtField.Shop);
		if (Type.Type == HhtRecordRule.TypeKyakusu) {
			_jan1 = _jan2 = string.Empty;
			if (await RegisterAsync(1, 0, $"客数 {int.Parse(ValueOf(HhtField.Kyakusu), CultureInfo.InvariantCulture)}人")) {
				var message = Message;
				Go(HhtPage.Menu, message);
			}
			return;
		}
		Go(HhtPage.Detail);
		ResetDetail();
		Info("バーコードを読んでください");
	}

	/// <returns>誤りの内容。設定できたら null</returns>
	private string? SetField(HhtFieldDef field, string input) {
		if (field.Masters.Length > 0) {
			if (FindMaster(field, input, out var error) is not { } item) return error;
			_values[field.Id] = item.Code;
			return null;
		}
		switch (field.Id) {
			case HhtField.DenDay or HhtField.NouhinDay:
				if (!HhtRecordRule.IsYmd(input)) return "日付が不正です";
				break;
			case HhtField.HanKubun:
				if (input[0] - '0' >= Type.KubunNames.Length) return "区分が不正です";
				break;
			case HhtField.Rate:
				if (!decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
					|| rate is <= 0 or > 999.9m || rate * 10 != decimal.Truncate(rate * 10)) return "掛率は0.1～999.9で入力してください";
				input = ((int)(rate * 10)).ToString("D5", CultureInfo.InvariantCulture);
				break;
			case HhtField.DenNo or HhtField.Tana or HhtField.HachuNo or HhtField.Kyakusu:
				if (!input.All(char.IsAsciiDigit)) return $"{field.Label}は数字で入力してください";
				if (field.Id == HhtField.Kyakusu && input.Trim('0').Length == 0) return "客数を入力してください";
				input = input.PadLeft(8, '0');
				break;
		}
		_values[field.Id] = input;
		return null;
	}

	/// <summary>完全一致を優先し、無ければ前0を除いて一意に決まるものを返す（HhtProcess のコード照合と同じ考え方）。</summary>
	private HhtMasterItem? FindMaster(HhtFieldDef field, string input, out string error) {
		error = $"{field.Label}が未登録です";
		if (input.Length == 0) return null;
		var masters = Masters.Where(x => field.Masters.Contains(x.Kubun)).ToList();
		if (masters.Find(x => x.Code == input) is { } exact) return exact;
		var key = input.TrimStart('0');
		var codes = masters.Where(x => x.Code.TrimStart('0') == key).DistinctBy(x => x.Code).ToList();
		if (codes.Count > 1) error = $"{field.Label}が複数あります。全桁で入力してください";
		return codes.Count == 1 ? codes[0] : null;
	}

	private void OnPickKey(HhtKey key, char value) {
		switch (key) {
			case HhtKey.Char:
				Append(value);
				Cursor = 0;
				break;
			case HhtKey.Back when Buffer.Length > 0:
				Buffer = Buffer[..^1];
				Cursor = 0;
				break;
			case HhtKey.Up:
				Cursor = Math.Max(0, Cursor - 1);
				break;
			case HhtKey.Down:
				Cursor = Math.Min(Math.Max(0, PickItems.Count - 1), Cursor + 1);
				break;
			case HhtKey.Enter when PickItems.ElementAtOrDefault(Cursor) is { } item:
				_values[CurrentField.Id] = item.Code;
				Go(HhtPage.Header);
				MoveField(FieldIndex + 1);
				break;
			case HhtKey.Escape or HhtKey.F4:
				Go(HhtPage.Header);
				MoveField(FieldIndex);
				break;
		}
	}

	#endregion

	#region 明細

	private void ResetDetail() {
		Stage = HhtStage.Jan1;
		Item = null;
		DefaultTanka = 0;
		_jan1 = _jan2 = string.Empty;
		_su = 0;
		ClearBuffer();
	}

	private async Task OnDetailKeyAsync(HhtKey key, char value) {
		switch (key) {
			case HhtKey.Char when Stage == HhtStage.Su && value == '-':
				Buffer = Buffer.StartsWith('-') ? Buffer[1..] : "-" + Buffer;
				break;
			case HhtKey.Char when Stage is HhtStage.Jan1 or HhtStage.Jan2 || char.IsAsciiDigit(value):
				Append(value);
				break;
			case HhtKey.Back when Buffer.Length > 0:
				Buffer = Buffer[..^1];
				_overflow = false;
				break;
			case HhtKey.F1:
				if (Type.Price == HhtPrice.Manual) {
					Fail("単価の入力が必要なため連続にできません");
					return;
				}
				State.Continuous = !State.Continuous;
				await SaveStateAsync();
				Info(State.Continuous ? "連続: 読取りだけで数量1を登録" : "連続を解除しました");
				break;
			case HhtKey.F2:
				ResetDetail();
				GoList();
				break;
			case HhtKey.F3:
				BeginSlip(Type, keepHeader: true);
				break;
			case HhtKey.F4:
				Go(HhtPage.Menu);
				break;
			case HhtKey.Escape when Stage != HhtStage.Jan1 || Buffer.Length > 0:
				ResetDetail();
				Info("取り消しました。バーコードを読んでください");
				break;
			case HhtKey.Escape:
				if (SlipRecords.Any()) {
					Go(HhtPage.Menu);
				}
				else {
					Go(HhtPage.Header);
					MoveField(Type.Fields.Length - 1);
				}
				break;
			case HhtKey.Enter:
				if (TakeBuffer() is string input) await ConfirmDetailAsync(input);
				break;
		}
	}

	private async Task ConfirmDetailAsync(string input) {
		switch (Stage) {
			case HhtStage.Jan1:
				if (input.Length < JanMinLength) {
					Fail(input.Length == 0 ? "バーコードを読んでください" : "JANコードの桁数が不足しています");
					return;
				}
				_jan1 = input;
				if (State.TwoStage) {
					Stage = HhtStage.Jan2;
					Info("下段のバーコードを読んでください");
					return;
				}
				await LookupAsync();
				break;
			case HhtStage.Jan2:
				if (input.Length == 0) {
					Fail("下段のバーコードを読んでください");
					return;
				}
				_jan2 = input;
				await LookupAsync();
				break;
			case HhtStage.Su:
				_su = 1;
				if (input.Length > 0 && (!int.TryParse(input, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _su) || _su == 0)) {
					Fail("数量を入力してください");
					return;
				}
				if (Type.Price == HhtPrice.JodaiFixed) {
					await RegisterDetailAsync(DefaultTanka);
					return;
				}
				Stage = HhtStage.Tanka;
				Info(DefaultTanka > 0 ? "単価を確認してください" : "単価を入力してください");
				break;
			case HhtStage.Tanka:
				if (input.Length == 0 && DefaultTanka == 0) {
					Fail("単価を入力してください");
					return;
				}
				await RegisterDetailAsync(input.Length == 0 ? DefaultTanka : int.Parse(input, CultureInfo.InvariantCulture));
				break;
		}
	}

	private async Task LookupAsync() {
		var request = new HhtItemRequest {
			Barcode = _jan1,
			Barcode2 = _jan2,
			Type0 = Type.Type,
			ShopCode = ValueOf(HhtField.Shop),
			ToriSaki = ValueOf(HhtField.ToriSaki),
			DenDay = ValueOf(HhtField.DenDay),
		};
		if (!_items.TryGetValue(request, out var item)) {
			try {
				item = await service.LookupItemAsync(request, Options(LookupTimeout));
			}
			catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated) {
				ResetDetail();
				RequireLogin();
				return;
			}
			catch (RpcException) {
				Item = new HhtItemReply();
				Stage = HhtStage.Su;
				Fail("未照合（サーバに接続できません）。数量を入力");
				return;
			}
			if (!item.Found) {
				var jan = Jan;
				ResetDetail();
				Fail(item.Multiple ? $"複数の商品に一致します {jan}" : $"商品が未登録です {jan}");
				return;
			}
			_items[request] = item;
		}
		Item = item;
		DefaultTanka = Type.Price switch {
			HhtPrice.Manual => 0,
			HhtPrice.JodaiRate when ValueOf(HhtField.Rate) is { Length: > 0 } rate =>
				(int)Math.Round(item.UnitPrice * int.Parse(rate, CultureInfo.InvariantCulture) / 1000m, MidpointRounding.AwayFromZero),
			_ => item.UnitPrice,
		};
		// 単価0の売上を黙って登録しないよう、上代が引けない商品は連続でも確認へ回す
		if (State.Continuous && Type.Price != HhtPrice.Manual && (DefaultTanka > 0 || Type.Price == HhtPrice.JodaiFixed)) {
			_su = 1;
			await RegisterDetailAsync(DefaultTanka);
			return;
		}
		Stage = HhtStage.Su;
		Info("数量を入力（空欄は1）");
	}

	private async Task RegisterDetailAsync(int tanka) {
		var name = Item is { Found: true } item ? $"{item.ProductName} {item.ColorName} {item.SizeName}".TrimEnd() : "（未照合）";
		if (await RegisterAsync(_su, tanka, name)) ResetDetail();
	}

	/// <summary>1行を端末に保存する。保存に失敗したら登録しない。</summary>
	private async Task<bool> RegisterAsync(int su, int tanka, string name) {
		if (State.Records.Count >= HhtRecordRule.MaxRecords) {
			Fail("未送信データが上限です。送信してください");
			return false;
		}
		// 採番し直した後は、次の番号が未送信の行と重なることがある
		var used = State.Records.Select(x => x.Record.Serial).ToHashSet();
		var serial = State.NextSerial;
		while (used.Contains(serial)) serial = NextOf(serial);
		var record = new HhtRecord {
			Type0 = Type.Type,
			Serial = serial,
			Slip = _slip,
			DenDay = ValueOf(HhtField.DenDay),
			Shop = ValueOf(HhtField.Shop),
			Tanto = ValueOf(HhtField.Tanto),
			HanKubun = Type.KubunNames.Length == 0 ? 9 : ValueOf(HhtField.HanKubun)[0] - '0',
			DenNo = FirstValue(HhtField.DenNo, HhtField.Customer, HhtField.Tana, HhtField.Kyakusu),
			Jan1 = _jan1,
			Jan2 = _jan2,
			Su = su,
			Tanka = tanka,
			ToriSaki = ValueOf(HhtField.ToriSaki),
			KakeRitsu = FirstValue(HhtField.Rate, HhtField.HachuNo, HhtField.NouhinDay),
		};
		if (HhtRecordRule.Validate(record) is string error) {
			Fail(error);
			return false;
		}
		var stored = new HhtStoredRecord { Record = record, Name = name };
		State.Records.Add(stored);
		State.NextSerial = NextOf(record.Serial);
		try {
			await SaveStateAsync();
		}
		catch (Exception) {
			State.Records.Remove(stored);
			State.NextSerial = record.Serial;
			Fail("端末に保存できません。登録していません");
			return false;
		}
		Info($"登録 {name} ×{su}");
		return true;
	}

	/// <summary>レイアウト上で同じ列を使う項目のうち、この区分で入力された値</summary>
	private string FirstValue(params HhtField[] fields) =>
		fields.Where(id => Type.Fields.Any(x => x.Id == id)).Select(ValueOf).FirstOrDefault(string.Empty);

	#endregion

	#region 一覧・送信

	private void GoList() {
		_listReturn = Page;
		Go(HhtPage.List, State.Records.Count == 0 ? "未送信データはありません" : "F1で削除");
		Cursor = Math.Max(0, State.Records.Count - 1);
	}

	private async Task OnListKeyAsync(HhtKey key) {
		if (ConfirmDelete) {
			ConfirmDelete = false;
			if (key != HhtKey.Enter || State.Records.ElementAtOrDefault(Cursor) is not { } target) {
				Info("削除をやめました");
				return;
			}
			State.Records.RemoveAt(Cursor);
			try {
				await SaveStateAsync();
			}
			catch (Exception) {
				State.Records.Insert(Cursor, target);
				Fail("端末に保存できません。削除していません");
				return;
			}
			Cursor = Math.Clamp(Cursor, 0, Math.Max(0, State.Records.Count - 1));
			Info("削除しました");
			return;
		}
		switch (key) {
			case HhtKey.Up:
				Cursor = Math.Max(0, Cursor - 1);
				break;
			case HhtKey.Down:
				Cursor = Math.Min(Math.Max(0, State.Records.Count - 1), Cursor + 1);
				break;
			case HhtKey.F1 when State.Records.ElementAtOrDefault(Cursor) is { } row:
				if (row.SendTried) {
					Fail("送信結果が未確定のため削除できません。再送してください");
					return;
				}
				ConfirmDelete = true;
				Info("削除しますか？ ENT:はい ESC:いいえ");
				break;
			case HhtKey.Escape or HhtKey.F4:
				Go(_listReturn, _listReturn == HhtPage.Detail ? "バーコードを読んでください" : "");
				break;
		}
	}

	private void GoSend() => Go(HhtPage.Send, State.Records.Count == 0 ? "未送信データはありません" : "ENTで送信します");

	private async Task OnSendKeyAsync(HhtKey key) {
		if (key is HhtKey.Escape or HhtKey.F4) Go(HhtPage.Menu);
		else if (key is HhtKey.Enter or HhtKey.F1) await SendAsync();
	}

	private async Task SendAsync() {
		var targets = State.Records.ToList();
		if (targets.Count == 0) {
			Fail("未送信データはありません");
			return;
		}
		// 送信前に「結果未確定」を保存する。応答前に画面が閉じられても、送った行を訂正させない
		var newlyTried = targets.Where(x => !x.SendTried).ToList();
		newlyTried.ForEach(x => x.SendTried = true);
		try {
			await SaveStateAsync();
		}
		catch (Exception) {
			newlyTried.ForEach(x => x.SendTried = false);
			Fail("端末に保存できません。送信していません");
			return;
		}
		HhtSendReply reply;
		try {
			reply = await service.SendRecordsAsync(new HhtSendRequest {
				HhtNo = State.HhtNo,
				TerminalId = State.TerminalId,
				Records = [.. targets.Select(x => x.Record)],
			}, Options(SendTimeout));
		}
		catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated) {
			// 認証で拒否された行は登録されていない
			newlyTried.ForEach(x => x.SendTried = false);
			await SaveStateAsync();
			RequireLogin();
			return;
		}
		catch (RpcException) {
			Fail("送信結果を確認できません。もう一度送信してください（二重登録にはなりません）");
			return;
		}
		switch (reply.Result) {
			case HhtSendResult.Ok:
				State.Records.RemoveAll(targets.Contains);
				await SaveStateAsync();
				Info($"送信完了 {targets.Count}件{(reply.AlreadyReceived > 0 ? $"（うち受信済み{reply.AlreadyReceived}件）" : "")}");
				break;
			case HhtSendResult.SerialConflict:
				newlyTried.ForEach(x => x.SendTried = false);
				Renumber(targets, reply);
				await SaveStateAsync();
				Fail($"{reply.Message}。採番し直しました。もう一度送信してください");
				break;
			default:
				newlyTried.ForEach(x => x.SendTried = false);
				await SaveStateAsync();
				Fail(reply.Message);
				break;
		}
	}

	/// <summary>
	/// 別の受信済みデータと重なった行だけを採番し直す。この行自身はサーバに登録されていないので二重にならない。
	/// </summary>
	private void Renumber(List<HhtStoredRecord> targets, HhtSendReply reply) {
		var conflicts = reply.ConflictSerials.ToHashSet();
		var used = targets.Select(x => x.Record.Serial).Concat(reply.UsedSerials).ToHashSet();
		foreach (var row in targets.Where(x => conflicts.Contains(x.Record.Serial)).ToList()) {
			while (!used.Add(State.NextSerial)) State.NextSerial = NextOf(State.NextSerial);
			row.Record.Serial = State.NextSerial;
			row.SendTried = false;
		}
		State.NextSerial = NextOf(State.NextSerial);
	}

	#endregion
}
