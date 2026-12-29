/*
# description
RoundRule は `round(X)` / `round(X, 桁数)` を、SQLite と同じ四捨五入になる形へ置き換えます（ルール A07）。

- PostgreSQL には `round(double precision, integer)` が無く、比率や平均単価の式がエラーになる。
- 実数の ROUND は PostgreSQL / MariaDB とも偶数丸めで、56.25 が 56.2 になる（SQLite は 56.3）。

実数を文字列経由で10進数にしてから丸めます。10進数へ直接キャストすると、PostgreSQL は有効15桁に
縮めるため 78.64999999999999 が 78.65 になり、丸めた結果が変わります。
結果は SQLite と同じ実数へ戻します（10進数のままだと 56 が 56.0 と印字される）。

# example
PostgreSQL: round(x, 1)  ->  (ROUND(((x)::double precision)::text::numeric, 1))::double precision
MariaDB   : round(x, 1)  ->  CAST(ROUND(CAST(CAST(x AS CHAR) AS DECIMAL(38,15)), 1) AS DOUBLE)
 */
namespace CvBase.Sql.Rules;

/// <summary>A07: round を四捨五入に揃える</summary>
public sealed class RoundRule : ISqlRewriteRule {

	/// <summary>(対象式, 桁数の式) から置換後の式を作る</summary>
	readonly Func<string, string, string> _build;
	/// <summary>変換済みの第1引数の末尾。もう一度変換にかけても重ねないために見る</summary>
	readonly string _convertedSuffix;

	RoundRule(Func<string, string, string> build, string convertedSuffix) {
		_build = build;
		_convertedSuffix = convertedSuffix;
	}

	/// <summary>PostgreSQL向け。</summary>
	public static RoundRule ForPostgre() => new((value, digits) =>
		$"(ROUND((({value})::double precision)::text::numeric, {digits}))::double precision", "::text::numeric");

	/// <summary>MariaDB向け。</summary>
	public static RoundRule ForMaria() => new((value, digits) =>
		$"CAST(ROUND(CAST(CAST({value} AS CHAR) AS DECIMAL(38,15)), {digits}) AS DOUBLE)", "AS DECIMAL(38,15))");

	public string Id => "A07-Round";

	public bool Apply(SqlRewriteContext context, int index) {
		if (!context.TryMatchCall(index, "round", out var open, out var close))
			return false;
		var args = context.SplitArguments(open, close);
		if (args.Count is < 1 or > 2)
			return false;
		var value = SqlArgumentReader.Text(context, args[0]);
		var digits = args.Count == 2 ? SqlArgumentReader.Text(context, args[1]) : "0";
		if (value.Length == 0 || digits.Length == 0 || value.EndsWith(_convertedSuffix, StringComparison.Ordinal))
			return false;
		context.ReplaceRange(index, close - index + 1, _build(value, digits));
		return true;
	}
}
