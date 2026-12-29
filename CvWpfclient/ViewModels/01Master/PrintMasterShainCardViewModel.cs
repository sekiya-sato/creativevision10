using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvBase;
using CvWpfclient.Helpers;

namespace CvWpfclient.ViewModels._01Master;

public partial class PrintMasterShainCardViewModel : BaseMenteViewModel<MasterShain> {
	[ObservableProperty]
	public partial string Title { get; set; } = "社員証カード印刷";

	[ObservableProperty]
	public partial long? ShainIdFrom { get; set; }

	[ObservableProperty]
	public partial long? ShainIdTo { get; set; }

	[ObservableProperty]
	public partial string ShainCodeFrom { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string ShainCodeTo { get; set; } = string.Empty;

	[ObservableProperty]
	public partial List<long> TenpoIds { get; set; } = [];

	[ObservableProperty]
	public partial string TenpoIdsText { get; set; } = "未選択";

	[ObservableProperty]
	public partial bool IsCode39 { get; set; } = true;

	protected override string? FormFile => IsCode39 ? "PrintMasterShainCard39.qfm" : "PrintMasterShainCard.qfm";

	// 共通の一覧取得は MasterShain だけを別名なしで読むため、印刷SQLの別名（A）は付けない
	protected override string? ListWhere => BuildListWhere(string.Empty);

	protected override string? ListOrder => "Code";

	string? BuildListWhere(string prefix) {
		var clauses = new List<string>();

		if (ShainIdFrom.HasValue) {
			clauses.Add($"{prefix}Id >= {ShainIdFrom.Value}");
		}
		if (ShainIdTo.HasValue) {
			clauses.Add($"{prefix}Id <= {ShainIdTo.Value}");
		}

		if (!string.IsNullOrWhiteSpace(ShainCodeFrom)) {
			clauses.Add($"{prefix}Code >= '{EscapeSqlLiteral(ShainCodeFrom)}'");
		}
		if (!string.IsNullOrWhiteSpace(ShainCodeTo)) {
			clauses.Add($"{prefix}Code <= '{EscapeSqlLiteral(ShainCodeTo)}'");
		}

		AddSelectedIdInClause(clauses, $"{prefix}Id_Tenpo", TenpoIds);

		return clauses.Count == 0 ? null : string.Join(" AND ", clauses);
	}

	[RelayCommand]
	void SelectShainIdFrom() {
		var shain = ShowSelectDialog<MasterShain>(typeof(MasterShain), "", "Id", startPos: ShainIdFrom ?? 0);
		if (shain == null) return;
		ShainIdFrom = shain.Id;
	}

	[RelayCommand]
	void SelectShainIdTo() {
		var shain = ShowSelectDialog<MasterShain>(typeof(MasterShain), "", "Id", startPos: ShainIdTo ?? 0);
		if (shain == null) return;
		ShainIdTo = shain.Id;
	}

	[RelayCommand]
	void SelectShainCodeFrom() {
		var shain = ShowSelectDialog<MasterShain>(typeof(MasterShain), "", "Code");
		// キャンセル時は入力済みの値を維持する
		if (shain == null) return;
		ShainCodeFrom = shain.Code ?? string.Empty;
	}

	[RelayCommand]
	void SelectShainCodeTo() {
		var shain = ShowSelectDialog<MasterShain>(typeof(MasterShain), "", "Code");
		// キャンセル時は入力済みの値を維持する
		if (shain == null) return;
		ShainCodeTo = shain.Code ?? string.Empty;
	}

	[RelayCommand]
	void SelectTenpoIds() {
		var selected = ShowMultiSelectDialog<MasterTokui>(
			typeof(MasterTokui),
			"TenType=6",
			"Code",
			TenpoIds,
			TenpoIds.FirstOrDefault());
		if (selected == null) return;
		TenpoIds = [.. selected.Select(x => x.Id)];
		TenpoIdsText = BuildSelectedText(selected);
	}

	[RelayCommand]
	void ClearTenpoIds() {
		TenpoIds = [];
		TenpoIdsText = "未選択";
	}

	static string BuildSelectedText(IReadOnlyList<MasterTokui> selected) {
		if (selected.Count == 0) return "未選択";
		return $"{selected.Count}件: {string.Join(", ", selected.Select(FormatSelectedItem))}";
	}

	// 表示書式は XAML 側の V*列共通表示(CodeNameViewDisplayConverter)と揃える
	static string FormatSelectedItem(MasterTokui item) =>
		CodeNameDisplay.Format(item.Id, item.Code, item.Name);

	protected override QueryListSqlParam? PrintBySqlParam {
		get {
			var query = new QueryListParam(typeof(MasterShain), BuildListWhere("A."), "A.Code", maxCount: ListMaxCount);
			var sql = $@"
select A.Code, A.Name,
__serverimgshain__(A.Code) 画像,
A.id_Tenpo,
coalesce(T.Name, '') 店舗名,
coalesce((select S.Name from MasterSysMan S limit 1), '') 自社名,
A.Id
from MasterShain A
left join MasterTokui T on T.Id = A.id_Tenpo
{query.AddWhereOrder()}
";
			return new QueryListSqlParam(typeof(MasterShain), sql, query.Parameters);
		}
	}

	[RelayCommand]
	async Task Init() { }
}
