using System.IO;
using System.Text.RegularExpressions;
using CvBase;
using CvBaseMariadb;
using CvBasePostgre;
using CvBaseSqlite;
using CvDomainLogic;
using MySqlConnector;
using Npgsql;

namespace UatVm.Scenarios;

/// <summary>
/// 総合テスト（totalflow）を MariaDB / PostgreSQL で行うための準備。マスタを投入したSQLiteの複製を、試験専用の置き場へDB切替と同じ処理で複写する。
/// <para>
/// 環境変数 <c>Database__Provider</c> が <c>MariaDb</c> / <c>Postgres</c> のときだけ働く。接続先のサーバ・ユーザは
/// <c>CvServer/appsettings.Development.json</c> の定義を使い、置き場は必ず <see cref="TargetName"/>
/// （MariaDB はデータベース、PostgreSQL はスキーマ）へ差し替える。複写は表を作り直すため、他のデータベース・スキーマは対象にしない。
/// </para>
/// </summary>
static class TotalFlowTarget {
	public const string TargetName = "cv_totalflow";

	public static void Prepare(string sqlitePath, Action<string> trace) {
		var provider = Environment.GetEnvironmentVariable("Database__Provider") ?? "";
		if (provider.Length == 0 || provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase)) return;

		var maria = provider.Equals("MariaDb", StringComparison.OrdinalIgnoreCase);
		if (!maria && !provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Database__Provider '{provider}' は MariaDb か Postgres を指定してください。");
		var settings = File.ReadAllText(Path.GetFullPath(Path.Combine("..", "CvServer", "appsettings.Development.json")));
		var match = Regex.Match(settings, $"\"{provider}\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
		if (!match.Success) throw new InvalidOperationException($"CvServer/appsettings.Development.json の ConnectionStrings に {provider} がありません。");
		var connectionString = maria ? CreateMariaDatabase(match.Groups[1].Value) : CreatePostgreSchema(match.Groups[1].Value);

		using (var from = ExDatabaseSqlite.GetDbConn(sqlitePath))
		using (ExDatabase to = maria ? ExDatabaseMaria.GetDbConn(connectionString) : ExDatabasePostgre.GetDbConn(connectionString)) {
			var current = to.ExecuteScalar<string>(maria ? "select database()" : "select current_schema()");
			if (current != TargetName) throw new InvalidOperationException($"複写先が {TargetName} ではありません: {current}");
			// 画面スレッドを待たせたまま await の続きを戻さないよう、別スレッドで最後まで読む
			Task.Run(async () => {
				await foreach (var step in new SwitchDb(from, to).CopyAllAsyncStream()) {
					if (step.IsError) throw new InvalidOperationException($"{step.StepName}: {step.ErrorMessage}");
				}
			}).GetAwaiter().GetResult();
		}
		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		// この後に起動するCvServerへ引き継ぐ
		Environment.SetEnvironmentVariable($"ConnectionStrings__{provider}", connectionString);
		trace($"{provider} の {TargetName} へ複写しました。");
	}

	static string CreateMariaDatabase(string source) {
		var builder = new MySqlConnectionStringBuilder(source) { Database = "" };
		using (var connection = new MySqlConnection(builder.ConnectionString)) {
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = $"create database if not exists {TargetName} character set utf8mb4 collate {ExDatabaseMaria.RequiredCollation}";
			command.ExecuteNonQuery();
		}
		builder.Database = TargetName;
		return builder.ConnectionString;
	}

	static string CreatePostgreSchema(string source) {
		var builder = new NpgsqlConnectionStringBuilder(source) { SearchPath = TargetName };
		using var connection = new NpgsqlConnection(builder.ConnectionString);
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = $"create schema if not exists {TargetName}";
		command.ExecuteNonQuery();
		return builder.ConnectionString;
	}
}
