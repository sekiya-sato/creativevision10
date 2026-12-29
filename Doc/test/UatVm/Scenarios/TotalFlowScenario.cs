using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using CvBase;
using CvWpfclient;
using CvWpfclient.ViewModels._00System;
using CvWpfclient.ViewModels._03Hatchu;
using CvWpfclient.ViewModels._04Juchu;
using CvWpfclient.ViewModels._05Shiire;
using CvWpfclient.ViewModels._06Uriage;
using CvWpfclient.ViewModels._08Zaiko;
using CvWpfclient.ViewModels._31Monthly;
using CvWpfclient.ViewModels.Sub;
using CvWpfclient.Views._00System;
using CvWpfclient.Views._03Hatchu;
using CvWpfclient.Views._04Juchu;
using CvWpfclient.Views._05Shiire;
using CvWpfclient.Views._06Uriage;
using CvWpfclient.Views._08Zaiko;
using CvWpfclient.Views._31Monthly;
using CvWpfclient.Views.Sub;
using UatVm.Seed;

namespace UatVm.Scenarios;

/// <summary>
/// 総合テスト。伝票を種類ごとの入力画面から登録・訂正・削除し、伝票ヘッダ・在庫・積送・受発注の完了・売掛・買掛・請求・支払を照合する。
/// <para>
/// ケースと期待値は <c>Doc/test/totalflow/cases.json</c>。製品コードを使わない <c>build_cases.py</c> が計算する。
/// 仕様書は <c>Doc/test/2026-12-24_総合テスト仕様書_伝票・在庫・掛・請求支払.md</c>。
/// </para>
/// <para>
/// <c>tag</c>（G-02〜G-05）の付いたケースは、正しい結果をまだ決めていない。期待値と違っても、現行コードの見込み（asis）と同じなら
/// 「判断待ち」として記録しFAILにしない。環境変数 <c>UATVM_TOTALFLOW_STRICT=1</c> でFAILにする。どちらとも違う値は常にFAIL。
/// </para>
/// </summary>
public static class TotalFlowScenario {
	static JsonElement _cases;
	static TotalFlowSeeder.Result? _m;
	static readonly Dictionary<string, long> _ids = [];
	static readonly List<string> _open = [];
	static readonly HashSet<string> _captured = [];
	static readonly Dictionary<string, (Window View, dynamic Vm, Func<string, string, Task> Run)> _views = [];
	static readonly bool _strict = Environment.GetEnvironmentVariable("UATVM_TOTALFLOW_STRICT") == "1";
	static string _screens = "";
	static long _pickId;
	static bool _hooked;

	public static void Seeder(string dbPath) {
		_cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "totalflow", "cases.json"))).RootElement;
		_m = TotalFlowSeeder.Seed(dbPath, _cases, m => Console.WriteLine($"[seed] {m}"));
		TotalFlowTarget.Prepare(dbPath, m => Console.WriteLine($"[seed] {m}"));
	}

	static TotalFlowSeeder.Result M => _m ?? throw new InvalidOperationException("シードが実行されていません（--no-seed は使えません）。");

	public static async Task RunAsync(VmSession session) {
		_screens = Path.Combine(Path.GetFullPath("..\\Doc\\test\\UatVm\\out"), "totalflow_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
		Directory.CreateDirectory(_screens);
		HookSelectDialog();
		NetworkQuiet.Start();
		DenpyoNewButtonScenario.EnsureRangeDialogAutoAnswered();
		// 選択ダイアログは設定件数までしか並べない。専用マスタはコード順で後ろになるため、この実行の間だけ上限を広げる
		var limit = AppGlobal.Application.Limit;
		AppGlobal.UpdateConfigValues(limit: 100_000);
		session.SetDialogResponder(r => r.Button is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK);
		try {
			foreach (var phase in _cases.GetProperty("phases").EnumerateArray()) {
				var id = Str(phase, "id");
				foreach (var step in _cases.GetProperty("steps").EnumerateArray().Where(s => Str(s, "phase") == id)) {
					try {
						await StepAsync(session, step);
					}
					catch (Exception ex) {
						session.Fail($"{Str(step, "id")}:例外", ex.ToString());
					}
				}
				await StockAsync(session, phase);
				if (id == "F7") {
					await RebuildTwiceAsync(session, phase);
					await ClosingTwiceAsync(session, phase);
				}
				if (id == "F8") await AfterCorrectionAsync(session, phase);
				if (id == "F8") await MasterFlagAsync(session);
			}
		}
		finally {
			session.SetDialogResponder(null);
			AppGlobal.UpdateConfigValues(limit: limit);
			session.Note("判断待ちの一覧", new { count = _open.Count, items = _open });
			Console.WriteLine($"判断待ち: {_open.Count} 件");
			foreach (var line in _open) Console.WriteLine("  " + line);
		}
	}

	// ---------------- 伝票の入力と照合 ----------------

	static async Task StepAsync(VmSession session, JsonElement step) {
		var (id, kind, op) = (Str(step, "id"), Str(step, "kind"), Str(step, "op"));
		var key = Opt(step, "target") ?? id;
		// 前の伝票の詳細取得が残っているうちに次へ進むと、取得が取り消されてエラー表示になる
		await NetworkQuiet.WaitAsync(500);
		session.ClearDialogs();
		if (kind == "chosei") {
			await ChoseiAsync(session, step);
		}
		else {
			var (view, vm, run) = await ViewAsync(session, kind);
			if (op == "insert") {
				vm.GoToNewCommand.Execute(null);
				await PickPartnersAsync(vm, kind, step);
				await NetworkQuiet.WaitAsync(100);
			}
			else {
				vm.Current = await SlipAsync(session, kind, _ids[key]);
				vm.SelectedTabIndex = 1;
				await NetworkQuiet.WaitAsync(500);
			}
			if (op != "delete") {
				SetHeader(vm.CurrentEdit, kind, step);
				if (kind is "nyukin" or "shiharai") SetKins(vm, step);
				else SetLines(vm, kind, step);
				// 明細を触ると税区分・税率をサーバから引き直す。利用者が登録ボタンを押すまでの間に相当する待ち
				await NetworkQuiet.WaitAsync(500);
				if (_captured.Add(kind) || id.StartsWith('G')) await CaptureAsync(session, view, $"{id}_{kind}");
			}
			await run(id, op switch { "insert" => "DoInsertOnDetailTabCommand", "update" => "DoUpdateOnDetailTabCommand", _ => "DoDeleteOnDetailTabCommand" });
			if (op == "insert") _ids[id] = (long)vm.CurrentEdit.Id;
		}
		var warnings = session.Dialogs.Where(d => d.Request.Image is MessageBoxImage.Error or MessageBoxImage.Warning).Select(d => d.Request.Message).ToList();
		if (!session.Check($"{id}:{Str(step, "what")} を{op switch { "insert" => "登録", "update" => "訂正", _ => "削除" }}", _ids.GetValueOrDefault(key) > 0 && warnings.Count == 0, new { id = _ids.GetValueOrDefault(key), warnings })) return;

		if (op == "delete") {
			session.Check($"{id}:伝票が消えている", await SlipAsync(session, kind, _ids[key]) == null);
		}
		else {
			var slip = await SlipAsync(session, kind, _ids[key]) ?? throw new InvalidOperationException("登録した伝票を読めません。");
			CheckSlip(session, id, kind, step, slip);
		}
		if (step.TryGetProperty("endFlag", out var end)) {
			var rel = Str(step, "rel");
			dynamic order = await SlipAsync(session, rel.StartsWith("SO") ? "juchu" : "hachu", _ids[rel]) ?? throw new InvalidOperationException($"{rel} を読めません。");
			Judge(session, $"{id}:{rel} の完了", Opt(step, "tag"), end.GetInt32().ToString(), Opt(step, "endFlagAsis"), ((int)order.EndFlag).ToString());
		}
	}

	static void CheckSlip(VmSession session, string id, string kind, JsonElement step, dynamic slip) {
		var tag = Opt(step, "tag");
		string Text(JsonElement e) {
			var parts = new List<string> { $"金額{e.GetProperty("kin").GetInt64()}" };
			if (e.TryGetProperty("su", out var su)) parts.Insert(0, $"数量{su.GetInt64()}");
			if (e.TryGetProperty("tax", out var tax)) parts.Add($"課税対象{Join(e.GetProperty("taxable"))} 税{Join(tax)} 合計{e.GetProperty("total").GetInt64()} 符号{e.GetProperty("flag").GetInt32()}");
			if (e.TryGetProperty("isPay", out var pay)) parts.Add($"掛計上{pay.GetInt32()}");
			return string.Join(" ", parts);
		}
		string actual;
		if (kind is "nyukin" or "shiharai") actual = $"金額{slip.KingakuTotal}";
		else {
			actual = $"数量{slip.SuTotal} 金額{slip.KingakuTotal}";
			if (step.GetProperty("expect").TryGetProperty("tax", out _)) {
				actual += $" 課税対象{slip.TaxableAmount1},{slip.TaxableAmount2},{slip.TaxableAmount3} 税{slip.Tax1},{slip.Tax2},{slip.Tax3} 合計{slip.Total} 符号{slip.CalcFlag}";
				if (kind is "uriage" or "shiire" or "material") actual += $" 掛計上{slip.IsPay}";
				session.CheckEqual($"{id}:区分", Int(step, "kubun"), (int)slip.Kubun);
			}
			if (Opt(step, "tori") is { } tori) session.CheckEqual($"{id}:取引先", kind is "hachu" or "shiire" or "material" ? M.Shiire[tori].Id : M.Tokui[tori].Id, kind switch { "tenuri" => (long)slip.Id_Tenpo, "hachu" or "shiire" or "material" => (long)slip.Id_Shiire, _ => (long)slip.Id_Tokui });
			session.CheckEqual($"{id}:明細行数", step.GetProperty("lines").GetArrayLength(), (int)slip.Jmeisai.Count);
		}
		Judge(session, $"{id}:伝票の数量・金額・税", tag, Text(step.GetProperty("expect")), step.TryGetProperty("asis", out var asis) ? Text(asis) : null, actual);

		var rel = Opt(step, "rel") is { } r ? _ids[r] : step.TryGetProperty("relNo", out var no) ? no.GetInt64() : 0;
		if (kind is not ("material" or "nyukin" or "shiharai" or "chosei")) session.CheckEqual($"{id}:関連No", rel, (long)slip.RelateNo1);
		if (tag == "G-05") _open.Add($"G-05 {id}: 関連No {rel} の伝票を警告なしで保存した");
	}

	static async Task PickPartnersAsync(dynamic vm, string kind, JsonElement step) {
		if (Opt(step, "tori") is { } tori) {
			switch (kind) {
				case "hachu" or "shiire" or "material": _pickId = M.Shiire[tori].Id; await vm.DoSelectShiireCommand.ExecuteAsync(null); break;
				case "shiharai": _pickId = M.Shiire[tori].Id; vm.DoSelectShiireCommand.Execute(null); break;
				case "nyukin": _pickId = M.Tokui[tori].Id; vm.DoSelectTokuiCommand.Execute(null); break;
				case "tenuri": _pickId = M.Tokui[tori].Id; await vm.DoSelectTenpoCommand.ExecuteAsync(null); break;
				default: _pickId = M.Tokui[tori].Id; await vm.DoSelectTokuiCommand.ExecuteAsync(null); break;
			}
		}
		if (kind != "tenuri" && Opt(step, "soko") is { } soko) {
			_pickId = M.Tokui[soko].Id;
			vm.DoSelectSokoCommand.Execute(null);
		}
		if (Opt(step, "ido") is { } ido) {
			_pickId = M.Tokui[ido].Id;
			vm.DoSelectIdoCommand.Execute(null);
		}
	}

	static void SetHeader(dynamic edit, string kind, JsonElement step) {
		edit.Memo = "totalflow " + Str(step, "id");
		if (kind is "nyukin" or "shiharai") { edit.KakeDay = Str(step, "kake"); return; }
		edit.DenDay = Str(step, "day");
		if (kind is "uriage" or "shiire" or "material") {
			edit.KakeDay = Str(step, "kake");
			edit.IsPay = Int(step, "isPay");
		}
		if (kind is "juchu" or "hachu") edit.NouhinDay = Str(step, "day");
		if (kind is not ("ido" or "idoOut" or "idoIn")) edit.Kubun = Int(step, "kubun");
		if (Opt(step, "rel") is { } rel) edit.RelateNo1 = _ids[rel];
		else if (step.TryGetProperty("relNo", out var no)) edit.RelateNo1 = no.GetInt64();
	}

	/// <summary>明細を入力する。訂正では残す行の数量だけを直し、不要な行を削除、足りない行を追加する</summary>
	static void SetLines(dynamic vm, string kind, JsonElement step) {
		var rest = new List<dynamic>();
		foreach (var row in vm.EditMeisai) rest.Add(row);
		foreach (var line in step.GetProperty("lines").EnumerateArray()) {
			var (sku, su) = (Str(line, "sku"), Int(line, "su"));
			var material = kind == "material";
			long shohin = sku == "" ? 0 : material ? M.Material[sku].Id : M.Sku[sku].Id_Shohin, col = sku == "" || material ? 0 : M.Sku[sku].Id_Col;
			var row = rest.FirstOrDefault(r => material ? r.Id_Material == shohin : r.Id_Shohin == shohin && r.Id_Col == col);
			if (row != null) {
				rest.Remove(row);
				if (row.Su != su) row.Su = su;
				continue;
			}
			vm.AddMeisaiCommand.Execute(null);
			row = vm.SelectedMeisai;
			if (material) {
				if (sku != "") (row.Id_Material, row.Code_Material, row.Mei_Material) = (shohin, M.Material[sku].Code, M.Material[sku].Name);
			}
			else if (sku != "") {
				var (p, d) = (M.Shohin[sku[..1]], M.Sku[sku]);
				(row.Id_Shohin, row.Code_Shohin, row.Mei_Shohin, row.Jodai, row.Gedai) = (p.Id, p.Code, p.Name, p.TankaJodai, p.TankaGenka);
				(row.Id_Col, row.Code_Col, row.Mei_Col, row.Id_Siz, row.Code_Siz, row.Mei_Siz, row.JanCode) = (d.Id_Col, d.Code_Col, d.Mei_Col, d.Id_Siz, d.Code_Siz, d.Mei_Siz, d.Jan1);
			}
			row.Tanka = Int(line, "tanka");
			row.Su = su;
			if (line.GetProperty("kin").ValueKind == JsonValueKind.Number) row.Kingaku = line.GetProperty("kin").GetInt64();
		}
		foreach (var row in rest) {
			vm.SelectedMeisai = row;
			vm.DeleteMeisaiCommand.Execute(null);
		}
	}

	static void SetKins(dynamic vm, JsonElement step) {
		while (vm.EditMeisai.Count > 0) {
			vm.SelectedMeisai = vm.EditMeisai[0];
			vm.DeleteMeisaiCommand.Execute(null);
		}
		foreach (var k in step.GetProperty("kins").EnumerateArray()) {
			vm.AddMeisaiCommand.Execute(null);
			_pickId = M.Kin[Str(k, "kin")].Id;
			vm.DoSelectKinCommand.Execute(vm.SelectedMeisai);
			vm.SelectedMeisai.Kingaku = k.GetProperty("amount").GetInt64();
		}
	}

	/// <summary>在庫強制調整は一覧に並べて絶対値を入れ、理由で増減を決める</summary>
	static async Task ChoseiAsync(VmSession session, JsonElement step) {
		var id = Str(step, "id");
		var d = session.OpenView<StockForceInputView, StockForceInputViewModel>();
		d.Input($"{id}:条件", vm => {
			vm.SokoCode = M.Tokui[Str(step, "soko")].Code; vm.DenDayText = Slash(Str(step, "day")); vm.Memo = "totalflow " + id;
			vm.ShohinCodeFrom = M.Shohin["A"].Code; vm.ShohinCodeTo = M.Shohin["N"].Code;
		});
		await d.RunAsync($"{id}:検索", vm => vm.SearchCommand);
		d.Input($"{id}:調整数", vm => {
			vm.SelectedReason = vm.Reasons.Single(x => x.Id == M.Riyu[Str(step, "reason")].Id);
			foreach (var line in step.GetProperty("lines").EnumerateArray()) {
				var sku = M.Sku[Str(line, "sku")];
				vm.Rows.Single(r => r.Id_Shohin == sku.Id_Shohin && r.Id_Col == sku.Id_Col && r.Id_Siz == sku.Id_Siz).InputSu = Math.Abs(Int(line, "su"));
			}
		});
		if (_captured.Add("chosei")) await CaptureAsync(session, d.View, $"{id}_chosei");
		await d.RunAsync($"{id}:登録", vm => vm.RegisterCommand);
		_ids[id] = d.Vm.RegisteredDenId;
	}

	static async Task<(Window View, dynamic Vm, Func<string, string, Task> Run)> ViewAsync(VmSession session, string kind) {
		if (_views.TryGetValue(kind, out var found)) return found;
		async Task<(Window, dynamic, Func<string, string, Task>)> Open<TView, TVm>() where TView : Window, new() where TVm : class {
			var d = session.OpenView<TView, TVm>();
			// 画面を開くと一覧を自動取得する。取得が終わる前に新規にすると一覧の先頭で上書きされるため待つ
			// （既定の期間に伝票が無ければ0件が正しいので、件数ではなく取得時間で判断する）
			await d.WaitAsync($"{kind}:一覧取得", vm => ((dynamic)vm).GetListTime > TimeSpan.Zero, 60_000);
			return (d.View, d.Vm, (name, command) => d.RunAsync($"{name}:{command}", vm => (IAsyncRelayCommand)typeof(TVm).GetProperty(command)!.GetValue(vm)!));
		}
		return _views[kind] = kind switch {
			"juchu" => await Open<JuchuInputView, JuchuInputViewModel>(),
			"hachu" => await Open<HachuInputView, HachuInputViewModel>(),
			"shiire" => await Open<ShiireInputView, ShiireInputViewModel>(),
			"uriage" => await Open<ShukkaUriageInputView, ShukkaUriageInputViewModel>(),
			"tenuri" => await Open<ShopUriageInputView, ShopUriageInputViewModel>(),
			"idoOut" => await Open<IdoInputOutView, IdoInputOutViewModel>(),
			"idoIn" => await Open<IdoInputUkeView, IdoInputUkeViewModel>(),
			"ido" => await Open<IdoInputSokuView, IdoInputSokuViewModel>(),
			"material" => await Open<MaterialInputView, MaterialInputViewModel>(),
			"nyukin" => await Open<NyukinInputView, NyukinInputViewModel>(),
			"shiharai" => await Open<ShiharaiInputView, ShiharaiInputViewModel>(),
			_ => throw new InvalidOperationException($"未対応の伝票種別です: {kind}"),
		};
	}

	/// <summary>伝票を1件読む。型は種別で決まるが、共通の項目だけを使うので dynamic で返す</summary>
	static async Task<dynamic?> SlipAsync(VmSession session, string kind, long id) {
		async Task<dynamic?> Read<T>() where T : BaseDbClass => (await session.QueryAsync<T>($"where Id={id}")).SingleOrDefault();
		return kind switch {
			"juchu" => await Read<Tran12Jyuchu>(), "hachu" => await Read<Tran13Hachu>(), "shiire" => await Read<Tran03Shiire>(), "uriage" => await Read<Tran00Uriage>(),
			"tenuri" => await Read<Tran01Tenuri>(), "idoOut" => await Read<Tran10IdoOut>(), "idoIn" => await Read<Tran11IdoIn>(), "ido" => await Read<Tran05Ido>(),
			"chosei" => await Read<Tran61Chosei>(), "material" => await Read<Tran02Material>(), "nyukin" => await Read<Tran06Nyukin>(), "shiharai" => await Read<Tran07Shiharai>(),
			_ => throw new InvalidOperationException($"未対応の伝票種別です: {kind}"),
		};
	}

	// ---------------- 在庫 ----------------

	static string SokoIn => string.Join(",", _cases.GetProperty("places").EnumerateArray().Select(p => M.Tokui[Str(p, "key")].Id));

	/// <summary>場所×SKUの在庫（月別）・現在庫・積送を照合する。W9・S9 は判断待ちケースの隔離用</summary>
	static async Task StockAsync(VmSession session, JsonElement phase) {
		var id = Str(phase, "id");
		var place = _cases.GetProperty("places").EnumerateArray().ToDictionary(p => M.Tokui[Str(p, "key")].Id, p => Str(p, "key"));
		var sku = M.Sku.ToDictionary(x => (x.Value.Id_Shohin, x.Value.Id_Col, x.Value.Id_Siz), x => x.Key);
		string Key(long soko, long shohin, long col, long siz) => place[soko] + "/" + (shohin == 0 ? "-" : sku[(shohin, col, siz)]);
		var month = await session.QueryAsync<SummaryStock>($"where Id_Soko IN ({SokoIn})");
		var real = await session.QueryAsync<SummaryRealStock>($"where Id_Soko IN ({SokoIn})");
		List<string> Monthly(Func<SummaryStock, int> value) => [.. month.Where(x => value(x) != 0).Select(x => $"{Key(x.Id_Soko, x.Id_Shohin, x.Id_Col, x.Id_Siz)}:{x.SumMonth}={value(x)}").Order(StringComparer.Ordinal)];
		List<string> Flat(JsonElement e) => [.. e.EnumerateObject().SelectMany(p => p.Value.EnumerateObject().Select(m => $"{p.Name}:{m.Name}={m.Value.GetInt32()}")).Order(StringComparer.Ordinal)];
		List<string> Total(JsonElement e) => [.. e.EnumerateObject().Select(p => (p.Name, Su: p.Value.EnumerateObject().Sum(m => m.Value.GetInt32()))).Where(x => x.Su != 0).Select(x => $"{x.Name}={x.Su}").Order(StringComparer.Ordinal)];
		var actual = new Dictionary<string, List<string>> {
			["月次在庫"] = Monthly(x => x.Su), ["積送"] = Monthly(x => x.TransitQty),
			["現在庫"] = [.. real.Where(x => x.Su != 0).Select(x => $"{Key(x.Id_Soko, x.Id_Shohin, x.Id_Col, x.Id_Siz)}={x.Su}").Order(StringComparer.Ordinal)],
		};
		Dictionary<string, List<string>> Want(JsonElement s) => new() { ["月次在庫"] = Flat(s.GetProperty("qty")), ["積送"] = Flat(s.GetProperty("transit")), ["現在庫"] = Total(s.GetProperty("qty")) };
		var expect = Want(phase.GetProperty("stock"));
		var asis = phase.TryGetProperty("stockAsis", out var a) ? Want(a) : null;
		foreach (var (name, got) in actual) {
			List<string> Pick(List<string> rows, bool isolated) => [.. rows.Where(x => (x.StartsWith("W9/") || x.StartsWith("S9/")) == isolated)];
			var (e, g) = (Pick(expect[name], false), Pick(got, false));
			session.Check($"{id}:{name}（{e.Count}件）", e.SequenceEqual(g), new { missing = e.Except(g), extra = g.Except(e) });
			if (asis != null) Judge(session, $"{id}:{name} W9・S9", "G-03/G-04", string.Join(" ", Pick(expect[name], true)), string.Join(" ", Pick(asis[name], true)), string.Join(" ", Pick(got, true)));
		}
	}

	// ---------------- 掛・請求・支払 ----------------

	static async Task RebuildAsync(VmSession session, string name, string target) {
		var d = session.OpenView<StockKakeUpdateView, StockKakeUpdateViewModel>();
		await d.RunAsync($"{name}:初期化", vm => vm.InitCommand);
		d.Input($"{name}:条件", vm => { vm.YearMonthFrom = "2026/10"; vm.YearMonthTo = "2026/11"; vm.UpdateTarget = target; });
		await d.RunAsync($"{name}:実行", vm => vm.ExecuteCommand);
		session.Check($"{name}:在庫・掛再更新（{target}）が完了", d.Vm.ProgressValue == 100 && d.Vm.StatusMessage.Contains("完了", StringComparison.Ordinal), new { d.Vm.StatusMessage });
	}

	/// <summary>全件再集計を2回行い、逐次更新後・1回目・2回目の在庫と掛が一致することを見る</summary>
	static async Task RebuildTwiceAsync(VmSession session, JsonElement phase) {
		var before = await StockSnapshotAsync(session);
		await RebuildAsync(session, "R1", "全て");
		var first = await StockSnapshotAsync(session);
		session.Check("R1:逐次更新後と再集計後の在庫が一致", before.SequenceEqual(first), new { rows = before.Count, onlyBefore = before.Except(first), onlyAfter = first.Except(before) });
		var kake1 = await KakeAsync(session, "R1", phase);
		await RebuildAsync(session, "R2", "全て");
		session.Check("R2:再集計を繰り返しても在庫が変わらない", first.SequenceEqual(await StockSnapshotAsync(session)));
		session.Check("R2:再集計を繰り返しても掛が変わらない", kake1.SequenceEqual(await KakeAsync(session, "R2", phase)));
	}

	static async Task<List<string>> StockSnapshotAsync(VmSession session) => [
		.. (await session.QueryAsync<SummaryStock>($"where Id_Soko IN ({SokoIn}) order by SumMonth, Id_Soko, Id_Shohin, Id_Col, Id_Siz")).Where(x => (x.Su | x.InQty | x.OutQty | x.TransitQty | x.ReserveQty) != 0)
			.Select(x => $"M:{x.SumMonth}:{x.Id_Soko}:{x.Id_Shohin}:{x.Id_Col}:{x.Id_Siz}:{x.Su}:{x.InQty}:{x.OutQty}:{x.TransitQty}:{x.ReserveQty}"),
		.. (await session.QueryAsync<SummaryRealStock>($"where Id_Soko IN ({SokoIn}) order by Id_Soko, Id_Shohin, Id_Col, Id_Siz")).Where(x => (x.Su | x.ReserveQty) != 0)
			.Select(x => $"R:{x.Id_Soko}:{x.Id_Shohin}:{x.Id_Col}:{x.Id_Siz}:{x.Su}:{x.ReserveQty}"),
	];

	static async Task<List<string>> KakeAsync(VmSession session, string name, JsonElement phase) {
		var uri = await session.QueryAsync<SummaryUriKake>($"where Id_Tokui IN ({TokuiIn}) order by DenMonth, Id_Tokui");
		var kai = await session.QueryAsync<SummaryKaiKake>($"where Id_Shiire IN ({ShiireIn}) order by DenMonth, Id_Shiire");
		var uriText = uri.ToDictionary(x => $"{x.DenMonth} {KeyOf(M.Tokui, x.Id_Tokui)}", x => Text(x, x.Uriage, x.TotalSales, x.TotalIn));
		var kaiText = kai.ToDictionary(x => $"{x.DenMonth} {KeyOf(M.Shiire, x.Id_Shiire)}", x => Text(x, x.Shiire, x.TotalShiire, x.TotalOut));
		Compare(session, $"{name}:売掛", phase.GetProperty("uriKake"), uriText, r => $"{Str(r, "ym")} {Str(r, "code")}");
		Compare(session, $"{name}:買掛", phase.GetProperty("kaiKake"), kaiText, r => $"{Str(r, "ym")} {Str(r, "code")}");
		return [.. uriText.Concat(kaiText).Select(x => x.Key + x.Value)];
	}

	static async Task CalcAsync<TView, TVm>(VmSession session, string name, string codeFrom, string codeTo, IEnumerable<(string Month, int Shime)> targets, bool reissue = false)
		where TView : Window, new() where TVm : BaseBillingCalculationViewModel {
		var d = session.OpenView<TView, TVm>();
		await d.WaitAsync($"{name}:締日一覧", vm => vm.ShimeItems.Count > 0);
		foreach (var (month, shime) in targets) {
			d.Input($"{name}:{month} {shime}", vm => { vm.BillingMonth = $"{month[..4]}/{month[4..]}"; vm.SelectedShime = shime; vm.TorihikiCodeFrom = codeFrom; vm.TorihikiCodeTo = codeTo; vm.IsReissue = reissue; });
			session.ClearDialogs();
			await d.RunAsync($"{name}:{month} {shime} 実行", vm => vm.ExecuteCommand);
			session.Check($"{name}:{month} 締日{shime} が完了", d.Vm.ProgressValue == 100 && session.Dialogs.All(x => x.Request.Image is not (MessageBoxImage.Error or MessageBoxImage.Warning)), new { d.Vm.StatusMessage });
		}
		if (_captured.Add(typeof(TView).Name)) await CaptureAsync(session, d.View, typeof(TView).Name);
	}

	static List<(string, int)> Bills => [.. _cases.GetProperty("bills").EnumerateArray().Select(b => (Str(b, "ym"), Int(b, "shime")))];
	static Task BillAsync(VmSession session, string name, IEnumerable<(string, int)>? targets = null, bool reissue = false) =>
		CalcAsync<BillingCalculationView, BillingCalculationViewModel>(session, name, M.Tokui["T1"].Code, M.Tokui["T9"].Code, targets ?? Bills, reissue);
	static Task PayAsync(VmSession session, string name) =>
		CalcAsync<PaymentCalculationView, PaymentCalculationViewModel>(session, name, M.Shiire["V1"].Code, M.Shiire["V9"].Code, Bills);

	static async Task ClosingTwiceAsync(VmSession session, JsonElement phase) {
		await BillAsync(session, "B1請求計算");
		var bill = await SeiAsync(session, "B1", phase);
		await BillAsync(session, "B2請求計算(再実行)");
		session.Check("B2:請求計算を繰り返しても請求残・請求番号が変わらない", bill.SequenceEqual(await SeiAsync(session, "B2", phase)));
		await PayAsync(session, "P1支払計算");
		var pay = await ShiAsync(session, "P1", phase);
		await PayAsync(session, "P2支払計算(再実行)");
		session.Check("P2:支払計算を繰り返しても支払残が変わらない", pay.SequenceEqual(await ShiAsync(session, "P2", phase)));
	}

	/// <summary>請求計算後に訂正した伝票が、再計算で請求残と売掛へ反映され、請求番号は再発行のときだけ進むこと</summary>
	static async Task AfterCorrectionAsync(VmSession session, JsonElement phase) {
		await BillAsync(session, "B3請求計算(訂正後)");
		await SeiAsync(session, "B3", phase);
		await PayAsync(session, "P3支払計算(訂正後)");
		await ShiAsync(session, "P3", phase);
		await RebuildAsync(session, "R3", "売掛のみ");
		await KakeAsync(session, "R3", phase);
		var before = await RenbanAsync(session);
		await BillAsync(session, "B4請求計算(再発行)", [("202610", 99)], reissue: true);
		session.CheckEqual("B4:再発行で連番が1進む", before + 1, await RenbanAsync(session));
		await SeiAsync(session, "B4", phase);
	}

	static async Task<long> RenbanAsync(VmSession session) =>
		(await session.QueryAsync<SummaryUriSei>($"where Id_Tokui={M.Tokui["T2"].Id} AND DenDay='20261031'")).Single().Renban;

	static async Task<List<string>> SeiAsync(VmSession session, string name, JsonElement phase) {
		var rows = await session.QueryAsync<SummaryUriSei>($"where Id_Tokui IN ({TokuiIn}) order by DenDay, Id_Tokui");
		var text = rows.ToDictionary(x => $"{x.DenDay} {KeyOf(M.Tokui, x.Id_Tokui)}", x => $"期間{x.DayFrom}-{x.DayTo} 予定{x.NyukinYoteiDay} " + Text(x, x.Uriage, x.TotalSales, x.TotalIn));
		Compare(session, $"{name}:請求", phase.GetProperty("uriSei"), text, r => $"{Str(r, "to")} {Str(r, "code")}");
		return [.. rows.Select(x => $"{x.SeikyuNo}:{x.Renban}"), .. text.Select(x => x.Key + x.Value)];
	}

	static async Task<List<string>> ShiAsync(VmSession session, string name, JsonElement phase) {
		var rows = await session.QueryAsync<SummaryKaiShi>($"where Id_Shiire IN ({ShiireIn}) order by DenDay, Id_Shiire");
		var text = rows.ToDictionary(x => $"{x.DenDay} {KeyOf(M.Shiire, x.Id_Shiire)}", x => $"期間{x.DayFrom}-{x.DayTo} 予定{x.ShiharaiYoteiDay} " + Text(x, x.Shiire, x.TotalShiire, x.TotalOut));
		Compare(session, $"{name}:支払", phase.GetProperty("kaiShi"), text, r => $"{Str(r, "to")} {Str(r, "code")}");
		return [.. text.Select(x => x.Key + x.Value)];
	}

	static void Compare(VmSession session, string name, JsonElement expected, Dictionary<string, string> actual, Func<JsonElement, string> key) {
		string Want(JsonElement r) {
			var head = r.TryGetProperty("from", out var from) ? $"期間{from.GetString()}-{Str(r, "to")} 予定{Str(r, "due")} " : "";
			long N(string p) => r.GetProperty(p).GetInt64();
			return head + $"本体{N("main")} 返品{N("henpin")} 値引{N("nebiki")} その他{N("sonota")} 課税対象{Join(r.GetProperty("taxable"))} 税{Join(r.GetProperty("tax"))} 合計{N("total")} 金種{Join(r.GetProperty("kins"))} 入出金{N("paid")} 残高{N("balance")}";
		}
		foreach (var row in expected.EnumerateArray()) {
			var tag = Str(row, "code") switch { "T7" or "V7" => "G-02", "T8" => "G-03/G-04", _ => null };
			Judge(session, $"{name} {key(row)}", tag, Want(row), row.TryGetProperty("asis", out var asis) ? asis.ValueKind == JsonValueKind.Null ? "行なし" : Want(asis) : null, actual.GetValueOrDefault(key(row), "行なし"));
		}
		var extra = actual.Keys.Except(expected.EnumerateArray().Select(key)).ToList();
		session.Check($"{name}:余分な行がない", extra.Count == 0, new { extra });
	}

	static string Text(dynamic x, long main, long total, long paid) =>
		$"本体{main} 返品{x.Henpin} 値引{x.Nebiki} その他{x.Sonota} 課税対象{x.TaxableAmount1},{x.TaxableAmount2},{x.TaxableAmount3} 税{x.Tax1},{x.Tax2},{x.Tax3} 合計{total} 金種{x.Cash},{x.Fee},{x.Densai},{x.Offset},{x.Other} 入出金{paid} 残高{x.Balance}";

	/// <summary>判断待ちの印があり、現行コードの見込みと一致した差だけを「判断待ち」にする</summary>
	static void Judge(VmSession session, string name, string? tag, string expected, string? asis, string actual) {
		if (!_strict && tag != null && actual != expected && actual == asis) {
			session.Note($"{name}:判断待ち {tag}", new { expected, actual });
			_open.Add($"{tag} {name}: 期待[{expected}] 実際[{actual}]");
			return;
		}
		session.CheckEqual(name, expected, actual);
	}

	/// <summary>商品マスタの「非課税」「在庫管理しない」を読み直して保存したとき、値が変わらないこと</summary>
	static async Task MasterFlagAsync(VmSession session) {
		foreach (var (key, name, value, count) in new[] { ("N", "消費税区分=0(非課税)", 0L, "Id_Tax"), ("F", "在庫管理=0(しない)", 0L, "IsZaiko") }) {
			var row = (await session.QueryAsync<MasterShohin>($"where Id={M.Shohin[key].Id}")).Single();
			if (key == "N") row.Id_Tax = value;
			else row.IsZaiko = (int)value;
			await session.UpdateAsync(row);
			// 読み戻しも通信で変わるため、サーバ側の条件に当てはまるかで確かめる
			var kept = (await session.QueryAsync<MasterShohin>($"where Id={row.Id} AND {count}={value}")).Count == 1;
			session.Check($"M1:商品マスタの{name} が保存後も残る", kept);
		}
	}

	// ---------------- 補助 ----------------

	/// <summary>選択ダイアログは、開いたら _pickId の行を選んで閉じる</summary>
	static void HookSelectDialog() {
		if (_hooked) return;
		_hooked = true;
		EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(async (sender, _) => {
			if (sender is not SelectWinView { DataContext: SelectWinViewModel vm }) return;
			for (var i = 0; i < 1200 && vm.ListData is not { Count: > 0 }; i++) await Task.Delay(50);
			var row = (vm.ListData ?? []).Cast<BaseDbClass>().FirstOrDefault(x => x.Id == _pickId);
			if (row == null) { vm.ExitCommand.Execute(null); return; }
			vm.Current = row;
			vm.DoSelectCommand.Execute(null);
		}));
	}

	static async Task CaptureAsync(VmSession session, Window view, string name) {
		await Application.Current.Dispatcher.InvokeAsync(view.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
		await Task.Delay(300);
		session.Note($"{name}:画面画像", new { path = ScreenLayoutCheck.SaveJpeg(view, _screens, name) });
	}

	static string TokuiIn => string.Join(",", M.Tokui.Where(x => x.Key[0] == 'T').Select(x => x.Value.Id));
	static string ShiireIn => string.Join(",", M.Shiire.Values.Select(x => x.Id));
	static string KeyOf<T>(Dictionary<string, T> map, long id) where T : BaseDbClass => map.Single(x => x.Value.Id == id).Key;
	static string Slash(string day) => $"{day[..4]}/{day[4..6]}/{day[6..]}";
	static string Join(JsonElement array) => string.Join(",", array.EnumerateArray().Select(x => x.GetInt64()));
	static string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;
	static string? Opt(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;
	static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();
}
