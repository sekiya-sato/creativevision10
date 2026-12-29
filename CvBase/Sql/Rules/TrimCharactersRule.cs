/*
# description
TrimCharactersRule は `ltrim(X, '文字')` / `rtrim(X, '文字')` を MariaDB の形へ置き換えます（ルール A08）。

MariaDB の LTRIM / RTRIM は引数が1個で、取り除く文字を指定できません。
SQLite の第2引数は「文字の集合」、MariaDB の `TRIM(LEADING s FROM X)` は「文字列」なので、
意味が同じになる1文字のリテラルだけを変換します。PostgreSQL は SQLite と同じ書き方が使えます。

# example
MariaDB: ltrim(x, '/')  ->  TRIM(LEADING '/' FROM x)
 */
namespace CvBase.Sql.Rules;

/// <summary>A08: 文字を指定した ltrim / rtrim（MariaDB向け）</summary>
public sealed class TrimCharactersRule : ISqlRewriteRule {

	public string Id => "A08-TrimCharacters";

	public bool Apply(SqlRewriteContext context, int index) {
		var side = "LEADING";
		if (!context.TryMatchCall(index, "ltrim", out var open, out var close)) {
			side = "TRAILING";
			if (!context.TryMatchCall(index, "rtrim", out open, out close))
				return false;
		}
		var args = context.SplitArguments(open, close);
		if (args.Count != 2 || SqlArgumentReader.SingleStringLiteral(context, args[1]) is not { Length: 1 } character)
			return false;
		var value = SqlArgumentReader.Text(context, args[0]);
		if (value.Length == 0)
			return false;
		context.ReplaceRange(index, close - index + 1, $"TRIM({side} {SqlArgumentReader.Quote(character)} FROM {value})");
		return true;
	}
}
