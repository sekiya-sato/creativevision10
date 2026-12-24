using System.Data;
using System.Text.Json;
using CvAsset;
using CvBase;
using CvBaseSqlite;
using Microsoft.Data.Sqlite;

namespace UatVm.Seed;

/// <summary>
/// 総合テスト（totalflow）の専用マスタを作る。内容は <c>Doc/test/totalflow/cases.json</c>（build_cases.py が出力）に従う。
/// <para>コードはすべて <c>UATVM-TF-</c> で始まり、既存のマスタ・伝票は変更しない。複製DBだけで使う。</para>
/// </summary>
public static class TotalFlowSeeder {
	/// <summary>記号から Id を引く表。商品は記号（A〜H）、SKUは記号＋1/2</summary>
	public sealed record Result(
		Dictionary<string, MasterTokui> Tokui, Dictionary<string, MasterShiire> Shiire, Dictionary<string, MasterShohin> Shohin,
		Dictionary<string, DerivedShohinColSiz> Sku, Dictionary<string, MasterMaterial> Material,
		Dictionary<string, MasterMeisho> Kin, Dictionary<string, MasterMeisho> Riyu);

	public static Result Seed(string dbPath, JsonElement cases, Action<string> trace) {
		if (DevDb.IsDevDb(dbPath)) throw new InvalidOperationException("totalflow は開発DB本体を更新しません。--sqlite で複製DBを指定してください。");
		using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
		connection.Open();
		var db = new ExDatabaseSqlite(connection) { KeepConnectionAlive = true };
		SeedSchema.ApplyMigrations(db, trace);
		var prefix = cases.GetProperty("prefix").GetString()!;
		if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM MasterTokui WHERE Code LIKE @0", prefix + "%") > 0) {
			throw new InvalidOperationException("このDBでは totalflow を実行済みです。新しい複製DBで実行してください。");
		}
		if (db.Fetch<MasterSysman>("order by Id").First().ShimeBi != 99) throw new InvalidOperationException("自社締日が末日(99)ではありません。期待値は末日を前提にしています。");

		var shain = db.Fetch<MasterShain>("order by Id").First();
		var vShain = new CodeNameView(shain.Id, shain.Code, shain.Name);
		db.BeginTransaction(IsolationLevel.Serializable);
		try {
			MasterMeisho Meisho(string kubun, string kubunName, string code, string name) {
				if (db.Fetch<MasterMeisho>("where Kubun=@0 AND Code=@1", kubun, code).FirstOrDefault() is { } found) return found;
				var row = Stamp(new MasterMeisho { Kubun = kubun, KubunName = kubunName, Code = code, Name = name, Ryaku = name });
				db.Insert(row);
				return row;
			}
			var brand = new[] { "B1", "B2", "B3", "B4" }.ToDictionary(x => x, x => Meisho(MasterMeisho.KubunBrand, "ブランド", "TF" + x, "UATブランド" + x));
			var item = new[] { "I1", "I2", "I3", "I4" }.ToDictionary(x => x, x => Meisho(MasterMeisho.KubunItem, "アイテム", "TF" + x, "UATアイテム" + x));
			var color = new[] { "1", "2" }.Select(x => Meisho(MasterMeisho.KubunColor, "カラー", "TF" + x, "UAT色" + x)).ToList();
			var size = new[] { "1", "2" }.Select(x => Meisho(MasterMeisho.KubunSize, "サイズ", "TF" + x, "UATサイズ" + x)).ToList();
			var kin = new[] { ("01", "現金"), ("02", "手数料"), ("03", "手形・電債"), ("04", "相殺"), ("05", "その他") }
				.ToDictionary(x => x.Item1, x => Meisho(MasterMeisho.KubunKin, "入金・支払方法", x.Item1, x.Item2));
			var riyu = new[] { ("10", "UAT増加"), ("20", "UAT減少") }.ToDictionary(x => x.Item1, x => Meisho(MasterMeisho.KubunChoseiRiyu, "調整理由", x.Item1, x.Item2));

			var tokui = new Dictionary<string, MasterTokui>();
			MasterTokui Tokui(string key, int tenType, JsonElement? pay) {
				var row = Stamp(new MasterTokui {
					Code = prefix + key, Name = "UAT総合 " + key, Ryaku = "UAT" + key, TenType = tenType, IsZaiko = tenType == 1 ? 0 : 1, IsPay = 1,
					RateProper = 60, RateSale = 60, Id_Shain = shain.Id, VShain = vShain,
				});
				if (pay is { } p) SetPay(row, p);
				db.Insert(row);
				return tokui[key] = row;
			}
			foreach (var p in cases.GetProperty("places").EnumerateArray()) Tokui(Str(p, "key"), Int(p, "tenType"), null);
			foreach (var p in cases.GetProperty("tokui").EnumerateArray()) Tokui(Str(p, "key"), 1, p);

			var shiire = new Dictionary<string, MasterShiire>();
			foreach (var p in cases.GetProperty("shiire").EnumerateArray()) {
				var key = Str(p, "key");
				var row = Stamp(new MasterShiire { Code = prefix + key, Name = "UAT総合 " + key, Ryaku = "UAT" + key, IsPay = 1, RateProper = 100, RateSale = 100, Id_Shain = shain.Id, VShain = vShain });
				SetPay(row, p);
				db.Insert(row);
				shiire[key] = row;
			}

			var shohin = new Dictionary<string, MasterShohin>();
			var sku = new Dictionary<string, DerivedShohinColSiz>();
			var soko = tokui["W1"];
			foreach (var p in cases.GetProperty("shohin").EnumerateArray()) {
				var key = Str(p, "key");
				var (b, i, genka) = (brand[Str(p, "brand")], item[Str(p, "item")], Int(p, "genka"));
				var row = Stamp(new MasterShohin {
					Code = prefix + key, Name = "UAT " + Str(p, "name"), Ryaku = "UAT" + key,
					Id_Brand = b.Id, VBrand = new CodeNameView(b.Id, b.Code, b.Name), Id_Item = i.Id, VItem = new CodeNameView(i.Id, i.Code, i.Name),
					Id_Tax = Int(p, "tax"), IsZaiko = Int(p, "isZaiko"), TankaJodaiOrg = Int(p, "jodai"), TankaJodai = Int(p, "jodai"), TankaGenka = genka, TankaShiire = genka,
					Id_Soko = soko.Id, VSoko = new CodeNameView(soko.Id, soko.Code, soko.Name),
					Jcolsiz = [.. Enumerable.Range(0, 2).Select(n => new MasterShohinColSiz {
						Id_Col = color[n].Id, Code_Col = color[n].Code, Mei_Col = color[n].Name, Id_Siz = size[n].Id, Code_Siz = size[n].Code, Mei_Siz = size[n].Name, Jan1 = $"UATTF{key}{n + 1}" })],
				});
				db.Insert(row);
				db.Execute(DerivedShohinColSiz.InsertSql, row.Id);
				shohin[key] = row;
				foreach (var d in db.Fetch<DerivedShohinColSiz>("where Id_Shohin=@0", row.Id)) sku[key + (d.Id_Col == color[0].Id ? "1" : "2")] = d;
			}

			var material = new Dictionary<string, MasterMaterial>();
			foreach (var p in cases.GetProperty("material").EnumerateArray()) {
				var key = Str(p, "key");
				db.Insert(material[key] = Stamp(new MasterMaterial { Code = prefix + key, Name = "UAT生地 " + key, Ryaku = "UAT" + key, Id_Tax = Int(p, "tax") }));
			}
			db.CompleteTransaction();
			trace($"totalflow 専用マスタ: 場所・得意先={tokui.Count} 仕入先={shiire.Count} 商品={shohin.Count} SKU={sku.Count} 生地付属={material.Count}");
			return new Result(tokui, shiire, shohin, sku, material, kin, riyu);
		}
		catch {
			db.AbortTransaction();
			throw;
		}
	}

	static void SetPay(MasterTorihiki row, JsonElement p) {
		var shime = p.GetProperty("shime").EnumerateArray().Select(x => x.GetInt32()).ToArray();
		(row.Shime1, row.Shime2, row.Shime3) = (shime[0], shime[1], shime[2]);
		(row.TaxCalcUnit, row.TaxRounding, row.PayMonth, row.PayDay) = (Int(p, "unit"), Int(p, "rounding"), Int(p, "payMonth"), Int(p, "payDay"));
	}

	static T Stamp<T>(T row) where T : BaseDbClass {
		row.Vdc = row.Vdu = Common.GetVdate();
		return row;
	}

	static string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;
	static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();
}
