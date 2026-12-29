using CvBaseSqlite;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.CvServer;

/// <summary>
/// 印刷データの取得(ExDatabase.RawExecCmd)
/// </summary>
[TestClass]
public sealed class RawExecCmdTests {
	[TestMethod]
	public void 列名が重複しても全列を順番どおり返す() {
		// PostgreSQL は別名の無い CASE 列を全て case と名付ける（納期予定表）
		using var conn = new SqliteConnection("Data Source=:memory:");
		conn.Open();
		using var db = new ExDatabaseSqlite(conn);

		var rows = db.RawExecCmd("select 1 as a, 2 as \"case\", 3 as \"case\", 4 as \"case\"");

		Assert.AreEqual("", db.RawLastError);
		CollectionAssert.AreEqual(new object[] { 1L, 2L, 3L, 4L }, rows[0].Values);
		CollectionAssert.AreEqual(new[] { "a", "case", "case_3", "case_4" }, rows[0].Keys);
	}
}
