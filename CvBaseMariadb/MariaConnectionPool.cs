using MySqlConnector;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;

namespace CvBaseMariadb;

/// <summary>
/// 接続文字列ごとの MariaDB 接続プール。プール自体はドライバ（<see cref="MySqlDataSource"/>）のものを使う。
/// <para>
/// ドライバの既定では接続を借りるたびにセッションの初期化が走り、消えた sql_mode を設定し直すため、
/// 要求ごとに2往復かかる。初期化を止め、セッション設定は新しくつないだときだけ行う。
/// 接続文字列に <c>ConnectionReset=true</c> を書くと、毎回初期化する動作に戻せる（設定は初期化のたびに当て直す）。
/// </para>
/// <para>
/// 初期化しないため、一時テーブルなどセッションの状態は次の利用者へ残る。一時テーブルは使う前に必ず空にすること。
/// </para>
/// </summary>
sealed class MariaConnectionPool {
	/// <summary>
	/// この時間を超えて使われなかった接続は、渡す前に疎通を確かめる（1往復）。
	/// サーバの wait_timeout や再起動で切れた接続を渡すと、最初のSQLが失敗するため。
	/// </summary>
	static readonly TimeSpan _idleCheck = TimeSpan.FromSeconds(30);

	static readonly ConcurrentDictionary<string, Lazy<MariaConnectionPool>> _pools = new(StringComparer.Ordinal);

	readonly MySqlDataSource _source;
	/// <summary>サーバ側の接続番号ごとの、最後に返却した時刻</summary>
	readonly ConcurrentDictionary<int, long> _returnedAt = new();

	MariaConnectionPool(string connectionString) {
		// ドライバにも NO_BACKSLASH_ESCAPES を伝える理由は ExDatabaseMaria.EnsureMariaConnection を参照
		var settings = new MySqlConnectionStringBuilder(connectionString) { NoBackslashEscapes = true };
		if (!settings.ContainsKey("ConnectionReset"))
			settings.ConnectionReset = false;
		var builder = new MySqlDataSourceBuilder(settings.ConnectionString);
		builder.UseConnectionOpenedCallback(static (context, _) => {
			if ((context.Conditions & (MySqlConnectionOpenedConditions.New | MySqlConnectionOpenedConditions.Reset)) != 0) {
				foreach (var command in CvBase.Sql.SqlDialects.Maria.SessionSetupCommands) {
					using var cmd = context.Connection.CreateCommand();
					cmd.CommandText = command;
					cmd.ExecuteNonQuery();
				}
			}
			return ValueTask.CompletedTask;
		});
		_source = builder.Build();
	}

	/// <summary>接続文字列に対応するプールを返す（無ければ作る）</summary>
	public static MariaConnectionPool Get(string connectionString) =>
		_pools.GetOrAdd(connectionString, static key => new Lazy<MariaConnectionPool>(() => new MariaConnectionPool(key))).Value;

	/// <summary>閉じた状態の接続を作る</summary>
	public MySqlConnection CreateConnection() {
		var conn = _source.CreateConnection();
		var session = 0;
		conn.StateChange += (_, e) => {
			if (e.CurrentState == ConnectionState.Open)
				session = conn.ServerThread;
			else if (e.CurrentState == ConnectionState.Closed && session != 0)
				_returnedAt[session] = Stopwatch.GetTimestamp();
		};
		return conn;
	}

	/// <summary>接続を開く。長く使われていなかった接続が切れていれば、プールを空にしてつなぎ直す</summary>
	public void Open(MySqlConnection conn) {
		conn.Open();
		if (!_returnedAt.TryRemove(conn.ServerThread, out var returned)
			|| Stopwatch.GetElapsedTime(returned) < _idleCheck
			|| conn.Ping())
			return;
		conn.Close();
		// 1本切れていれば、同じ時期の他の接続も切れている可能性が高い
		MySqlConnection.ClearPool(conn);
		_returnedAt.Clear();
		conn.Open();
	}
}
