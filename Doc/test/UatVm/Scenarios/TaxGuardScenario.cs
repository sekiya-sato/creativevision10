using System.Reflection;
using System.Windows;
using CodeShare;
using CommunityToolkit.Mvvm.Input;
using CvBase;
using CvWpfclient.ViewModels._03Hatchu;
using CvWpfclient.ViewModels._04Juchu;
using CvWpfclient.ViewModels._05Shiire;
using CvWpfclient.ViewModels._06Uriage;
using CvWpfclient.Views._03Hatchu;
using CvWpfclient.Views._04Juchu;
using CvWpfclient.Views._05Shiire;
using CvWpfclient.Views._06Uriage;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using UatVm.Seed;

namespace UatVm.Scenarios;

/// <summary>
/// 明細を入力した直後の登録で税が正しく保存されること、消費税区分を取得できないときの警告、
/// 一覧で行を続けて選んだときの詳細取得エラーの表示を確認する。
/// <para>実行は必ず開発DBの複製で行う（<c>--sqlite &lt;複製DB&gt; --manage-server</c>）。商品・生地付属マスタの税区分と伝票を書き換える。</para>
/// </summary>
public static class TaxGuardScenario {
	const long MissingId = 999_999_999;
	static string _dbPath = "";
	static long _shohin, _material, _shiire, _tokui, _tenpo;

	/// <summary>商品と生地・付属を1件ずつ8%（区分2）にする</summary>
	public static void Seeder(string dbPath) {
		if (DevDb.IsDevDb(dbPath)) throw new InvalidOperationException("taxguard は開発DB本体を更新しません。--sqlite で複製DBを指定してください。");
		_dbPath = dbPath;
		_shohin = Scalar("select min(Id) from MasterShohin");
		_material = Scalar("select min(Id) from MasterMaterial");
		_shiire = Scalar("select min(Id) from MasterShiire");
		_tokui = Scalar("select min(Id) from MasterTokui where TenType=1");
		_tenpo = Scalar("select min(Id) from MasterTokui where TenType in (3,6)");
		Scalar($"update MasterShohin set Id_Tax=2 where Id={_shohin}; update MasterMaterial set Id_Tax=2 where Id={_material}; select 1");
	}

	static long Scalar(string sql) {
		using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = sql;
		return command.ExecuteScalar() is long value ? value : 0;
	}

	public static async Task RunAsync(VmSession session) {
		session.SetDialogResponder(_ => MessageBoxResult.Yes);
		session.Note("対象", new { _shohin, _material, _shiire, _tokui, _tenpo });
		NetworkQuiet.Start();

		await ImmediateSaveAsync<HachuInputView, HachuInputViewModel>(session, "発注");
		await ImmediateSaveAsync<JuchuInputView, JuchuInputViewModel>(session, "受注");
		var shiire = await ImmediateSaveAsync<ShiireInputView, ShiireInputViewModel>(session, "仕入");
		await ImmediateSaveAsync<ShukkaUriageInputView, ShukkaUriageInputViewModel>(session, "出荷売上");
		await ImmediateSaveAsync<ShopUriageInputView, ShopUriageInputViewModel>(session, "店舗売上");
		await ImmediateSaveAsync<MaterialInputView, MaterialInputViewModel>(session, "生地付属仕入");
		await MissingMasterAsync(session, shiire);
		await FetchFailureAsync(session);
		await HenpinAsync(session);
		await DetailLoadAsync(session);
	}

	/// <summary>画面を開く。初期表示の一覧条件はハーネスが取り消すため、一覧は空のまま使う</summary>
	static async Task<ViewDriver<TVm>> OpenAsync<TView, TVm>(VmSession session) where TView : Window, new() where TVm : class {
		var d = session.OpenView<TView, TVm>();
		await NetworkQuiet.WaitAsync(500);
		return d;
	}

	/// <summary>新規伝票に1行（数量1・単価1000）入れる。通信の完了は待たない</summary>
	static void Fill(dynamic vm, long? item = null) {
		vm.GoToNewCommand.Execute(null);
		var edit = vm.CurrentEdit;
		edit.Memo = "taxguard";
		switch ((object)edit) {
			case Tran13Hachu x: (x.Id_Shiire, x.Id_Soko) = (_shiire, _tenpo); break;
			case Tran12Jyuchu x: (x.Id_Tokui, x.Id_Soko) = (_tokui, _tenpo); break;
			case Tran03Shiire x: (x.Id_Shiire, x.Id_Soko) = (_shiire, _tenpo); break;
			case Tran00Uriage x: (x.Id_Tokui, x.Id_Soko) = (_tokui, _tenpo); break;
			case Tran01Tenuri x: (x.Id_Tenpo, x.Id_Soko) = (_tenpo, _tenpo); break;
			case Tran02Material x: x.Id_Shiire = _shiire; break;
		}
		vm.AddMeisaiCommand.Execute(null);
		var row = vm.SelectedMeisai;
		if (row is Tran99MaterialMeisai) row.Id_Material = item ?? _material; else row.Id_Shohin = item ?? _shohin;
		row.Tanka = 1000;
		row.Su = 1;
	}

	static async Task<ViewDriver<TVm>> ImmediateSaveAsync<TView, TVm>(VmSession session, string name) where TView : Window, new() where TVm : class {
		var d = await OpenAsync<TView, TVm>(session);
		dynamic vm = d.Vm;
		Fill(vm);
		await ((IAsyncRelayCommand)vm.DoInsertOnDetailTabCommand).ExecuteAsync(null);
		// 保存された伝票（サーバの応答で一覧へ追加した行）を見る
		var saved = vm.Current;
		session.Check($"{name}:登録できる", (long)saved.Id > 0, new { message = (string)vm.Message });
		session.CheckEqual($"{name}:入力直後の登録でも課税対象が8%側に入る", "0,1000", $"{saved.TaxableAmount1},{saved.TaxableAmount2}");
		session.CheckEqual($"{name}:明細の消費税区分", 2L, (long)saved.Jmeisai[0].Id_Tax);
		await NetworkQuiet.WaitAsync(300);
		return d;
	}

	static async Task MissingMasterAsync(VmSession session, ViewDriver<ShiireInputViewModel> d) {
		foreach (var answer in new[] { MessageBoxResult.No, MessageBoxResult.Yes }) {
			session.ClearDialogs();
			session.SetDialogResponder(r => r.Message.Contains("【警告】") ? answer : MessageBoxResult.Yes);
			Fill(d.Vm, MissingId);
			await d.Vm.DoInsertOnDetailTabCommand.ExecuteAsync(null);
			session.CheckEqual($"商品マスタなし:警告（{answer}）", 1, session.Dialogs.Count(x => x.Request.Message.Contains("商品マスタに登録がなく")));
			session.CheckEqual($"商品マスタなし:{answer}なら{(answer == MessageBoxResult.Yes ? "標準税率で登録" : "登録しない")}", answer == MessageBoxResult.Yes, d.Vm.Current.Id > 0);
			await NetworkQuiet.WaitAsync(300);
		}
		session.CheckEqual("商品マスタなし:標準税率の課税対象", 1000L, d.Vm.Current.TaxableAmount1);
		session.SetDialogResponder(_ => MessageBoxResult.Yes);
	}

	/// <summary>表の名前を一時的に変え、サーバの取得を失敗させる</summary>
	static async Task FetchFailureAsync(VmSession session) {
		var d = await OpenAsync<ShiireInputView, ShiireInputViewModel>(session);
		session.ClearDialogs();
		Scalar("alter table MasterShohin rename to MasterShohin_taxguard; select 1");
		try {
			Fill(d.Vm);
			await d.Vm.DoInsertOnDetailTabCommand.ExecuteAsync(null);
			session.CheckEqual("取得失敗:警告", 1, session.Dialogs.Count(x => x.Request.Message.Contains("登録を中止しました")));
			session.CheckEqual("取得失敗:登録しない", 0L, d.Vm.Current.Id);
		}
		finally {
			Scalar("alter table MasterShohin_taxguard rename to MasterShohin; select 1");
		}
		await d.Vm.DoInsertOnDetailTabCommand.ExecuteAsync(null);
		session.Check("取得失敗:復旧後にそのまま登録できる", d.Vm.Current.Id > 0);
		session.CheckEqual("取得失敗:復旧後の課税対象", 1000L, d.Vm.Current.TaxableAmount2);
	}

	/// <summary>仕入返品は一覧から登録するため別の処理。登録前の税の取得だけを呼んで確認する</summary>
	static async Task HenpinAsync(VmSession session) {
		const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
		var type = typeof(HenpinInputViewModel);
		async Task<(bool Ok, string Tax)> LoadAsync(long shohin, MessageBoxResult answer) {
			session.ClearDialogs();
			session.SetDialogResponder(_ => answer);
			var vm = new HenpinInputViewModel { Rows = [new() { Id_Shohin = shohin, InputSu = 1 }] };
			type.GetField("kakeDay", Private)!.SetValue(vm, "20261101");
			var ok = await (Task<bool>)type.GetMethod("LoadMeisaiTaxAsync", Private)!.Invoke(vm, [CancellationToken.None])!;
			var found = (Dictionary<long, (long TaxId, int Rate)>)type.GetField("meisaiTaxByShohin", Private)!.GetValue(vm)!;
			return (ok, string.Join(",", found.Values));
		}
		session.CheckEqual("仕入返品:商品の税区分と税率", (true, "(2, 8)"), await LoadAsync(_shohin, MessageBoxResult.No));
		session.CheckEqual("仕入返品:商品マスタなし・Noなら中止", (false, ""), await LoadAsync(MissingId, MessageBoxResult.No));
		session.CheckEqual("仕入返品:商品マスタなしの警告", 1, session.Dialogs.Count(x => x.Request.Message.Contains("商品マスタに登録がなく")));
		session.CheckEqual("仕入返品:商品マスタなし・Yesなら標準税率", (true, "(1, 10)"), await LoadAsync(MissingId, MessageBoxResult.Yes));
		session.SetDialogResponder(_ => MessageBoxResult.Yes);
	}

	/// <summary>詳細取得の応答を遅らせた仕入入力。取り消されたときは実際の通信と同じ例外にする</summary>
	sealed class SlowShiireViewModel : ShiireInputViewModel {
		public HashSet<long> FailIds { get; } = [];
		protected override async ValueTask<CvMsg> SendMessageAsync(CvMsg message, CancellationToken ct) {
			var id = Current.Id;
			await Task.Delay(300, CancellationToken.None);
			if (ct.IsCancellationRequested) throw new RpcException(new Status(StatusCode.Cancelled, "Call canceled by the client."));
			if (FailIds.Contains(id)) throw new RpcException(new Status(StatusCode.Unavailable, "試験用の失敗"));
			return await base.SendMessageAsync(message, ct);
		}
	}

	static async Task DetailLoadAsync(VmSession session) {
		var rows = await session.QueryAsync<Tran03Shiire>("where Id in (select Id from Tran03Shiire order by Id desc limit 3)");
		var vm = new SlowShiireViewModel { ListData = [.. rows] };
		int Errors() => session.Dialogs.Count(x => x.Request.Message.Contains("詳細取得失敗"));
		async Task SelectAsync(int index, int wait) {
			vm.Current = vm.ListData[index];
			await Task.Delay(wait);
		}

		session.ClearDialogs();
		await SelectAsync(0, 300); // 0.2秒後に取得が始まり、応答前に次の行を選ぶ
		await SelectAsync(1, 300);
		session.Check("詳細取得:後の行の取得中は読込中のまま", vm.IsDetailLoading);
		await SelectAsync(2, 1200);
		session.CheckEqual("詳細取得:取り消した取得のエラーは出さない", 0, Errors());
		session.Check("詳細取得:読込中が終わる", !vm.IsDetailLoading);

		vm.FailIds.Add(rows[0].Id);
		await SelectAsync(0, 300);
		await SelectAsync(1, 1200);
		session.CheckEqual("詳細取得:途中の行の失敗は出さない", 0, Errors());
		await SelectAsync(0, 1200);
		session.CheckEqual("詳細取得:最後に選んだ行の失敗は1回出す", 1, Errors());
	}
}
