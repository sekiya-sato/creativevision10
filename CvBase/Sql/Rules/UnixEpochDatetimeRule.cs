/*
# description
UnixEpochDatetimeRule は `datetime(秒,'unixepoch','localtime')` を日時の式へ置き換えます（ルール B10）。

更新日時の列（Vdc / Vdu）は UTC の Ticks で、マスタ一覧の印刷が `__serverdate__` からこの形を作ります。
SQLite の `localtime` は CvServer のタイムゾーンですが、MariaDB / PostgreSQL の関数で変換すると
DBサーバやセッションのタイムゾーンになります。CvServer の時差を秒で足して合わせます
（時差は現在の値を使う。夏時間のある地域では、過去の日時が1時間ずれることがある）。

この形以外の datetime は変換しません。

# example
PostgreSQL: datetime(s,'unixepoch','localtime')  ->  (timestamp '1970-01-01' + ((s) + 32400) * interval '1 second')
MariaDB   : datetime(s,'unixepoch','localtime')  ->  DATE_ADD('1970-01-01', INTERVAL FLOOR((s) + 32400) SECOND)
 */
namespace CvBase.Sql.Rules;

/// <summary>B10: UNIX秒からのローカル日時を写像する</summary>
public sealed class UnixEpochDatetimeRule : ISqlRewriteRule {

	/// <summary>(秒の式, 時差の秒数) から日時の式を作る</summary>
	readonly Func<string, long, string> _build;

	UnixEpochDatetimeRule(Func<string, long, string> build) {
		_build = build;
	}

	/// <summary>PostgreSQL向け。</summary>
	public static UnixEpochDatetimeRule ForPostgre() =>
		new((seconds, offset) => $"(timestamp '1970-01-01' + (({seconds}) + {offset}) * interval '1 second')");

	/// <summary>MariaDB向け。除算が小数になるため、秒未満を落とす。</summary>
	public static UnixEpochDatetimeRule ForMaria() =>
		new((seconds, offset) => $"DATE_ADD('1970-01-01', INTERVAL FLOOR(({seconds}) + {offset}) SECOND)");

	public string Id => "B10-UnixEpoch";

	public bool Apply(SqlRewriteContext context, int index) {
		if (!context.TryMatchCall(index, "datetime", out var open, out var close))
			return false;
		var args = context.SplitArguments(open, close);
		if (args.Count != 3
			|| !IsLiteral(context, args[1], "unixepoch")
			|| !IsLiteral(context, args[2], "localtime"))
			return false;
		var seconds = SqlArgumentReader.Text(context, args[0]);
		if (seconds.Length == 0)
			return false;
		var offset = (long)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalSeconds;
		context.ReplaceRange(index, close - index + 1, _build(seconds, offset));
		return true;
	}

	static bool IsLiteral(SqlRewriteContext context, (int Start, int End) argument, string value) =>
		string.Equals(SqlArgumentReader.SingleStringLiteral(context, argument), value, StringComparison.OrdinalIgnoreCase);
}
