/*
# description
MeisaiTaxResolver は伝票明細の消費税区分（商品または生地・付属マスタの Id_Tax）と、伝票日付時点の税率を取得して保持するクラスです。
登録直前は ResolveForSaveAsync で全明細の取得完了を待ち、取得できないときは警告します。

# example
readonly MeisaiTaxResolver taxResolver = MeisaiTaxResolver.For<MasterShohin>("商品マスタ", x => x.Id_Tax);
 */
using CvBase;
using System.Windows;

namespace CvWpfclient.Helpers;

/// <summary>明細の消費税区分と税率の取得・保持。画面（ViewModel）ごとに1つ持つ。</summary>
public sealed class MeisaiTaxResolver {
	readonly string masterLabel;
	readonly Func<long, Task<long?>> findTaxId;
	/// <summary>マスタId → Id_Tax。取得できたものだけを持つ（未登録・失敗は次回に取り直す）。</summary>
	readonly Dictionary<long, long> taxIdCache = [];
	Dictionary<long, int> rates = [];
	string? ratesDay;

	MeisaiTaxResolver(string masterLabel, Func<long, Task<long?>> findTaxId) {
		this.masterLabel = masterLabel;
		this.findTaxId = findTaxId;
	}

	public static MeisaiTaxResolver For<TMaster>(string masterLabel, Func<TMaster, long> taxIdOf) where TMaster : BaseDbClass =>
		new(masterLabel, async id => await AppGlobal.LogicFindMasterById<TMaster>(id) is { } master ? taxIdOf(master) : null);

	/// <summary>
	/// 消費税区分を返す。マスタ未指定の明細は標準税率。マスタに登録がなければ null、通信・サーバの失敗は例外。
	/// </summary>
	public async Task<long?> FindTaxIdAsync(long idMaster) {
		if (idMaster <= 0) return TaxCalculator.StandardTaxId;
		if (taxIdCache.TryGetValue(idMaster, out var cached)) return cached;
		var taxId = await findTaxId(idMaster);
		if (taxId is { } found) taxIdCache[idMaster] = found;
		return taxId;
	}

	/// <summary>
	/// 伝票日付時点の消費税区分1-3の税率をまとめて取得する。同じ伝票日付なら何もしない。
	/// 管理マスタを取得できないときは、税率0のまま計算しないよう例外にする。
	/// </summary>
	public async Task EnsureRatesAsync(string denDay) {
		if (ratesDay == denDay) return;
		if ((await AppGlobal.LogicGetSysman()).Id <= 0) throw new InvalidOperationException("管理マスタ（税率）を取得できません。");
		Dictionary<long, int> loaded = [];
		for (long taxId = 1; taxId <= 3; taxId++) {
			loaded[taxId] = await AppGlobal.LogicGetTax((int)taxId, denDay);
		}
		(rates, ratesDay) = (loaded, denDay);
	}

	/// <summary>
	/// 取得済みの税率を返す。<see cref="TaxCalculator.Apply"/> の rateOf にそのまま渡せる。
	/// Id_Tax&lt;=0(非課税)は0を返す(<see cref="AppGlobal.LogicGetTax"/> は0を渡すと例外になるため呼ばない)。
	/// </summary>
	public int RateOf(long taxId) => taxId <= 0 ? 0 : rates.GetValueOrDefault(taxId);

	public string MissingMessage(int count) =>
		$"{masterLabel}に登録がなく、消費税区分を取得できない明細が {count} 件あります。標準税率（{RateOf(TaxCalculator.StandardTaxId)}%）で計算します。";

	/// <summary>
	/// 登録直前に、全明細の消費税区分と税率がそろうまで待つ。待つ間に明細や伝票日付が変わった分も取得する。
	/// 取得に失敗したときは警告して null を返す（登録しない）。マスタに登録がない明細は、標準税率で登録してよいか警告して確かめる。
	/// </summary>
	/// <returns>マスタId → 消費税区分。登録を中止するときは null。</returns>
	public async Task<Dictionary<long, long>?> ResolveForSaveAsync(Func<IEnumerable<long>> idMasters, Func<string> denDay, Window? owner, CancellationToken ct) {
		Dictionary<long, long?> found = [];
		try {
			while (true) {
				var rest = idMasters().Where(id => !found.ContainsKey(id)).Distinct().ToList();
				if (rest.Count == 0 && ratesDay == denDay()) break;
				await EnsureRatesAsync(denDay());
				foreach (var id in rest) {
					ct.ThrowIfCancellationRequested();
					found[id] = await FindTaxIdAsync(id);
				}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException) {
			MessageEx.ShowWarningDialog(
				$"{masterLabel}の消費税区分または税率を取得できないため、登録を中止しました。\n通信状態を確認して、もう一度登録してください。\n{ex.Message}",
				owner: owner);
			return null;
		}
		var missing = idMasters().Count(id => found[id] is null);
		if (missing > 0 && MessageEx.ShowQuestionDialog($"【警告】{MissingMessage(missing)}\nこのまま登録しますか？", owner: owner) != MessageBoxResult.Yes) {
			return null;
		}
		return found.ToDictionary(x => x.Key, x => x.Value ?? TaxCalculator.StandardTaxId);
	}
}
