/*
# description
MariaSqlDialect は SQLite 方言のSQLを MariaDB 向けへ変換します。

Phase 1 ではルールを1つも持ちません。変換は行われず、SQLite固有構文が残っていることを
検出して報告するだけです。ルールは Phase 2 以降で
SQLite固有構文をルール登録順に変換し、後続ルールが扱う構文を前段で壊さないようにします。

セッション設定は Phase 1 から入れます。`PIPES_AS_CONCAT` と `NO_BACKSLASH_ESCAPES` の
2語だけで、文字列連結 `||`（約110箇所）と `ESCAPE '\'`（6箇所）がSQL書換なしで解決します。
`ONLY_FULL_GROUP_BY` と `STRICT_TRANS_TABLES` は入れません（SQLiteの緩さに合わせる）。

MariaDB は下限を 10.11 LTS とします。json_each の変換に使う JSON_TABLE が 10.6 以降で、
10.6 は既にEOLのためです。

# example
var sql = SqlDialects.Maria.Translate(clientSql);
 */
using CvBase.Share;
using CvBase.Sql.Rules;

namespace CvBase.Sql.Dialects;

/// <summary>MariaDB向けの方言変換</summary>
public sealed class MariaSqlDialect : SqlDialectBase {

	/// <summary>方言名</summary>
	public const string DialectName = nameof(EnumSqlDialect.MariaDb);

	public MariaSqlDialect() : base(DialectName, BuildRules()) {
	}

	/// <summary>JSON配列再構築の派生表を外す（MariaDBは派生表から外側の列を参照できないため）</summary>
	protected override string PreTranslate(string sql) => JsonArrayRebuildFlattenRule.Apply(sql);

	/// <summary>
	/// 変換ルール。Phase 3 以降で B01〜B08 を追加する。
	/// </summary>
	static IEnumerable<ISqlRewriteRule> BuildRules() => [
		new ScalarMinMaxRule(),
		RoundRule.ForMaria(),
		new TrimCharactersRule(),
		GroupConcatRule.ForMaria(),
		JsonExtractRule.ForMaria(),
		JsonEachRule.ForMaria(),
		new JsonEachKeyRule(),
		JsonFunctionRule.JsonCastForMaria(),
		JsonFunctionRule.JsonTypeForMaria(),
		JsonRenameRule.GroupArrayForMaria(),
		new UpsertHeaderRule(),
		new ExcludedColumnRule(),
		UnixEpochDatetimeRule.ForMaria(),
		StrftimeRule.ForMaria(),
		PrintfRule.ForMaria(),
		DateModifierRule.ForMaria(),
		JuliandayDiffRule.ForMaria(),
		CastTypeRule.ForMaria(),
		JsonRenameRule.LengthForMaria(),
		ReservedIdentifierRule.ForMaria(),
	];

	/// <summary>
	/// 変換なしでそのまま通るSQLite固有構文。MariaDBに同名・同意味の関数があるもの。
	/// <para>
	/// <c>json_group_array</c> は MariaDB では <c>JSON_ARRAYAGG</c> で名前が違い、
	/// さらに順序保証が異なるためここには含めない（サーバ層で個別に対応する）。
	/// </para>
	/// <para>
	/// <c>A05-GroupConcat</c> は1引数形（既定セパレータ <c>,</c> が同じ）と、
	/// 2引数形を <see cref="Rules.GroupConcatRule"/> が <c>SEPARATOR</c> 形へ差し替えた結果の
	/// 両方がここに当たる（差し替え後も関数名は同じなので目録の語句一致で再び拾われる）。
	/// その代わり DISTINCT 付きなど変換できない形も MariaDB では報告されない。
	/// これは PostgreSQL 側が同じ構文を報告するため、開発時の自己検査では気付ける。
	/// </para>
	/// </summary>
	protected override IReadOnlySet<string> NativeConstructIds { get; } =
		new HashSet<string>([
			"A01-Ifnull",
			"A05-GroupConcat",
			"B03-JsonValid",
			"B04-JsonObject",
			"B04-JsonSet",
			// json_type は LOWER(JSON_TYPE(x)) へ変換するが、変換後も同名関数が残る（ifnull と同じ扱い）
			"B09-JsonType",
		], StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// 接続確立直後に流すセッション設定。
	/// SQLと同じ意味を持たせるための最小限にとどめる。
	/// <c>div_precision_increment</c> は除算の小数桁数。既定の4桁では、比率を丸める前に桁が落ちて
	/// SQLite（実数の除算）と末尾が変わることがある。
	/// </summary>
	public override IReadOnlyList<string> SessionSetupCommands => [
		"SET SESSION sql_mode = CONCAT(@@sql_mode, ',PIPES_AS_CONCAT,NO_BACKSLASH_ESCAPES'), div_precision_increment = 12",
	];

	public override IReadOnlyList<string> Validate(string serverVersion) {
		var version = SqlDialectVersions.Parse(serverVersion);
		if (version == null)
			return [$"MariaDBのバージョンを判定できません。値={serverVersion}"];
		return version < SqlDialectVersions.MariaMinimum
			? [$"MariaDB {SqlDialectVersions.MariaMinimum} 以降が必要です(JSON_TABLE)。接続先={version}"]
			: [];
	}
}
