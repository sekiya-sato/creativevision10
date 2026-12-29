/*
# description
CastTypeRule は `CAST(x AS <型>)` の型名を対象DBの型名へ置き換えます（ルール A02）。

SQLite の型名はストレージクラス名（TEXT / REAL / INTEGER）で、MariaDB の CAST では使えません。
PostgreSQL は TEXT / INTEGER をそのまま解釈しますが、`REAL` は単精度になり
51,659,401 のような金額の下位桁が落ちるため、倍精度の `double precision` にします。

実測ではクライアントSQLに `AS REAL` 65箇所、`AS TEXT` 32箇所、`AS INTEGER` 5箇所あります。
除算やROUNDの結果型に関わるため、`AS REAL` → `DOUBLE` は数値の一致確認が必要です
（差分テストの対象）。

置き換えるのは CAST の括弧内で深さ0にある `AS` の直後の型名1語だけです。
型名が写像表に無ければ何もしません。

整数への CAST は SQLite だけが小数を切り捨て、MariaDB / PostgreSQL は四捨五入します。
さらに MariaDB は整数どうしの `/` も小数を返すため、`cast((x*8)/100 as integer)` の税額が1円ずれます。
中身が小数になり得る（除算・小数リテラル・実数への CAST・ROUND を含む）ときだけ、先に切り捨てます。
それ以外は桁の大きいIdや時刻の値を実数に通さないよう、従来どおり型名だけを置き換えます。

# example
cast(a as text)     ->  cast(a as CHAR)
cast(a/b as real)   ->  cast(a/b as DOUBLE)
MariaDB   : cast(a/100 as integer)  ->  cast(TRUNCATE(a/100,0) as SIGNED)
PostgreSQL: cast(a/100 as integer)  ->  cast(TRUNC(a/100) as integer)
 */
namespace CvBase.Sql.Rules;

/// <summary>A02: CAST の型名を写像する</summary>
public sealed class CastTypeRule : ISqlRewriteRule {

	static readonly HashSet<string> _integerTypes = new(["INTEGER", "INT", "BIGINT"], StringComparer.OrdinalIgnoreCase);

	readonly Dictionary<string, string> _typeMap;
	readonly Func<string, string> _truncate;

	/// <param name="typeMap">SQLiteの型名 → 対象DBの型名</param>
	/// <param name="truncate">式の小数部を切り捨てる式を作る</param>
	public CastTypeRule(IDictionary<string, string> typeMap, Func<string, string> truncate) {
		_typeMap = new Dictionary<string, string>(typeMap, StringComparer.OrdinalIgnoreCase);
		_truncate = truncate;
	}

	/// <summary>MariaDB向けの型写像。</summary>
	public static CastTypeRule ForMaria() => new(new Dictionary<string, string> {
		["TEXT"] = "CHAR",
		["REAL"] = "DOUBLE",
		["INTEGER"] = "SIGNED",
		["INT"] = "SIGNED",
		["BIGINT"] = "SIGNED",
		["NUMERIC"] = "DECIMAL",
		["BLOB"] = "BINARY",
	}, body => $"TRUNCATE({body},0)");

	/// <summary>PostgreSQL向けの型写像。整数型は名前を変えず、切り捨てだけを行う。</summary>
	public static CastTypeRule ForPostgre() => new(new Dictionary<string, string> {
		["REAL"] = "double precision",
	}, body => $"TRUNC({body})");

	public string Id => "A02-CastType";

	public bool Apply(SqlRewriteContext context, int index) {
		if (!context.TryMatchCall(index, "cast", out var open, out var close))
			return false;

		// 括弧内で深さ0にある AS を探す。入れ子のCASTやCASTを含む式には手を出さない
		var depth = 0;
		for (var i = open + 1; i < close; i++) {
			var token = context.Tokens[i];
			if (token.IsOperator("(")) {
				depth++;
				continue;
			}
			if (token.IsOperator(")")) {
				depth--;
				continue;
			}
			if (depth != 0 || !token.IsWord("as"))
				continue;

			var typeIndex = context.NextCode(i);
			if (typeIndex < 0 || typeIndex >= close)
				return false;
			var typeToken = context.Tokens[typeIndex];
			if (typeToken.Kind != SqlTokenKind.Word)
				return false;
			var mapped = _typeMap.GetValueOrDefault(typeToken.Text);
			var truncates = _integerTypes.Contains(typeToken.Text) && MayBeFractional(context, open + 1, i - 1);
			if (mapped == null && !truncates)
				return false;
			// 型名の後ろが閉じ括弧でなければ `AS DECIMAL(10,2)` のような形なので触らない
			if (context.NextCode(typeIndex) != close)
				return false;
			// 後ろから差し替える（前の位置をずらさないため）
			if (mapped != null)
				context.Replace(typeIndex, mapped);
			if (truncates)
				context.ReplaceRange(open + 1, i - open - 1, _truncate(context.TextOf(open + 1, i - 1).Trim()) + " ");
			return true;
		}
		return false;
	}

	/// <summary>
	/// 式が小数を返し得るか。除算・小数リテラル・実数への CAST・ROUND のいずれかを含むかで判定する。
	/// 走査は右から左なので、内側の CAST と ROUND は変換済みの断片(Raw)になっている。
	/// </summary>
	bool MayBeFractional(SqlRewriteContext context, int start, int end) {
		// 切り捨て済みの式はもう一度包まない
		var first = context.NextCode(start - 1);
		if (first >= 0 && (context.Tokens[first].IsWord("trunc") || context.Tokens[first].IsWord("truncate")))
			return false;
		for (var i = start; i <= end; i++) {
			var token = context.Tokens[i];
			if (token.IsOperator("/"))
				return true;
			if (token.Kind == SqlTokenKind.Number && token.Text.Contains('.'))
				return true;
			if (token.Kind == SqlTokenKind.Raw
				&& (token.Text == _typeMap["REAL"] || token.Text.Contains("ROUND(", StringComparison.Ordinal)))
				return true;
		}
		return false;
	}
}
