using CvBase;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;

namespace TestSqlDialect;

/// <summary>
/// サーバは要求ごとに <see cref="ExDatabase"/> を作って破棄する。破棄で接続がプールへ戻らないと、
/// MariaDB / PostgreSQL の接続数の上限に達して全要求が失敗する。
/// </summary>
[TestClass]
public class ConnectionLifetimeTests {
	[TestMethod]
	[DataRow("MariaDb")]
	[DataRow("Postgre")]
	public void 破棄すると接続を手放す(string provider) {
		// 接続先は要らない（開かずに作り、破棄後に接続の参照が残らないことで判定する）
		ExDatabase db = provider == "MariaDb"
			? CvBaseMariadb.ExDatabaseMaria.GetDbConn("Server=localhost;Database=dummy;Uid=u;Pwd=p;", isOpen: false)
			: CvBasePostgre.ExDatabasePostgre.GetDbConn("Host=localhost;Database=dummy;Username=u;Password=p", isOpen: false);
		Assert.IsNotNull(db.Connection);

		db.Dispose();

		Assert.IsNull(db.Connection);
	}

	[TestMethod]
	[DataRow("", false)]
	[DataRow("ConnectionReset=true;", true)]
	public void MariaDBは指定がなければ借りるたびの初期化をしない(string option, bool expected) {
		using var db = CvBaseMariadb.ExDatabaseMaria.GetDbConn($"Server=localhost;Database=dummy;Uid=u;Pwd=p;{option}", isOpen: false);

		var settings = new MySqlConnector.MySqlConnectionStringBuilder(db.Connection!.ConnectionString);
		Assert.AreEqual(expected, settings.ConnectionReset);
		// プールから作った接続でも '\' の前提がサーバの設定と揃っている
		Assert.IsTrue(db.IsNoBackslashEscapes);
	}

	[TestMethod]
	public void SQLiteも破棄すると接続を閉じ_破棄前は閉じない() {
		var file = Path.Combine(Path.GetTempPath(), $"cv10-lifetime-{Guid.NewGuid():N}.db");
		try {
			var db = CvBaseSqlite.ExDatabaseSqlite.GetDbConn(file);
			var conn = db.Connection!;
			db.Execute("create table T(Id integer)");
			db.BeginTransaction();
			db.Execute("insert into T values(1)");
			db.CompleteTransaction();
			// 照会や確定のたびに閉じると、接続単位の PRAGMA が失われる
			Assert.AreEqual(ConnectionState.Open, conn.State);
			Assert.AreEqual(1, db.ExecuteScalar<int>("select count(*) from T"));

			db.Dispose();

			Assert.AreEqual(ConnectionState.Closed, conn.State);
		}
		finally {
			Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
			foreach (var path in new[] { file, file + "-wal", file + "-shm" })
				File.Delete(path);
		}
	}
}
