/*
# description
CategoryARuleTests は カテゴリA の変換ルール（T2）を検証します。

- A01 ifnull → coalesce（PostgreSQLのみ。MariaDBは同名関数なので書き換えない）
- A02 CAST の型名写像（MariaDBのみ。PostgreSQLはSQLiteの型名をそのまま解釈する）
- A03 予約語と衝突する列名の引用
- A04 PostgreSQL の ORDER BY へ NULLS FIRST（既定は無効）

いずれも「一致しない形は書き換えない」ことを併せて確認します。文字列リテラルや
コメントの中の同名語が書き換わらないことが、現行SQLiteを壊さない前提になります。
 */
using CvBase.Sql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TestSqlDialect;

[TestClass]
public sealed class CategoryARuleTests {

	[TestInitialize]
	public void Setup() {
		SqlDialectOptions.Mode = SqlDialectMode.Auto;
		SqlDialectOptions.EnableNullsFirst = false;
	}

	[TestCleanup]
	public void Cleanup() {
		SqlDialectOptions.Mode = SqlDialectMode.Auto;
		SqlDialectOptions.EnableNullsFirst = false;
	}

	// ---- A01 ifnull ----

	[TestMethod]
	public void A01_PostgreSQLはifnullをcoalesceにする() {
		Assert.AreEqual("select coalesce(a, 0) from T",
			SqlDialects.Postgre.Translate("select ifnull(a, 0) from T"));
		Assert.AreEqual("select COALESCE(a, 0) from T".Replace("COALESCE", "coalesce"),
			SqlDialects.Postgre.Translate("select IFNULL(a, 0) from T"));
	}

	[TestMethod]
	public void A01_JSONの値と数値の既定値はnumericへ型を合わせる() {
		// PostgreSQL の ->> はテキストを返し coalesce(text, 0) は型エラーになるため
		Assert.AreEqual("select cast(coalesce(nullif(((m.value)::jsonb ->> 'Su'),'')::numeric, 0) as integer) from T",
			SqlDialects.Postgre.Translate("select cast(ifnull(json_extract(m.value,'$.Su'),0) as integer) from T"));
		Assert.AreEqual("where coalesce(nullif(((V)::jsonb ->> 'Sid'),'')::numeric, 0) <> @0",
			SqlDialects.Postgre.Translate("where ifnull(json_extract(V, '$.Sid'),  0) <> @0"));
		// 文字列の既定値は従来どおり関数名だけ置き換える
		Assert.AreEqual("select coalesce(((V)::jsonb ->> 'Cd'), '') from T",
			SqlDialects.Postgre.Translate("select ifnull(json_extract(V,'$.Cd'), '') from T"));
	}

	[TestMethod]
	public void A01_入れ子のifnullも全て置き換える() {
		Assert.AreEqual("select coalesce(coalesce(a,b), 0) from T",
			SqlDialects.Postgre.Translate("select ifnull(ifnull(a,b), 0) from T"));
	}

	[TestMethod]
	public void A01_MariaDBはifnullを書き換えない() {
		const string sql = "select ifnull(a, 0) from T";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A01_MariaDBはifnullを未対応構文として報告しない() {
		Assert.AreEqual(0, SqlDialects.Maria.Inspect("select ifnull(a,0) from T").Count);
	}

	[TestMethod]
	public void A01_文字列とコメントの中は書き換えない() {
		Assert.AreEqual("select 'ifnull(a)' from T",
			SqlDialects.Postgre.Translate("select 'ifnull(a)' from T"));
		Assert.AreEqual("select 1 -- ifnull(a)\r\nfrom T",
			SqlDialects.Postgre.Translate("select 1 -- ifnull(a)\r\nfrom T"));
	}

	[TestMethod]
	public void A01_括弧が続かない語は書き換えない() {
		Assert.AreEqual("select ifnull from T", SqlDialects.Postgre.Translate("select ifnull from T"));
	}

	// ---- A02 CAST ----

	[TestMethod]
	public void A02_MariaDBはCASTの型名を写像する() {
		Assert.AreEqual("select cast(a as CHAR) from T", SqlDialects.Maria.Translate("select cast(a as text) from T"));
		Assert.AreEqual("select cast(a/b as DOUBLE) from T", SqlDialects.Maria.Translate("select cast(a/b as real) from T"));
		Assert.AreEqual("select cast(a as SIGNED) from T", SqlDialects.Maria.Translate("select cast(a as integer) from T"));
	}

	[TestMethod]
	public void A02_PostgreSQLはREALを倍精度にする() {
		Assert.AreEqual("select cast(a as double precision) from T", SqlDialects.Postgre.Translate("select cast(a as real) from T"));
	}

	[TestMethod]
	public void A02_小数になり得る式の整数CASTは切り捨てる() {
		// 納品書の税額。MariaDB は整数どうしの / も小数になり、CAST は四捨五入になる
		Assert.AreEqual("cast(TRUNCATE(abs(x)*8/100,0) as SIGNED)", SqlDialects.Maria.Translate("cast(abs(x)*8/100 as integer)"));
		Assert.AreEqual("cast(TRUNC(a * 1000.0) as integer)", SqlDialects.Postgre.Translate("cast(a * 1000.0 as integer)"));
		Assert.AreEqual("cast(TRUNC(cast(a as double precision)) as integer)", SqlDialects.Postgre.Translate("cast(cast(a as real) as integer)"));
		// 小数にならない式は、桁の大きい値を実数に通さないよう包まない
		Assert.AreEqual("cast(a + '1/2' as integer)", SqlDialects.Postgre.Translate("cast(a + '1/2' as integer)"));
	}

	[TestMethod]
	public void A07_roundは10進数で四捨五入する() {
		Assert.AreEqual("(ROUND(((x)::double precision)::text::numeric, 1))::double precision", SqlDialects.Postgre.Translate("round(x, 1)"));
		Assert.AreEqual("CAST(ROUND(CAST(CAST(x AS CHAR) AS DECIMAL(38,15)), 0) AS DOUBLE)", SqlDialects.Maria.Translate("round(x)"));
		foreach (var dialect in new[] { SqlDialects.Postgre, SqlDialects.Maria }) {
			var once = dialect.Translate("cast(round(a/b, 1) as integer)");
			StringAssert.Contains(once, "TRUNC");
			Assert.AreEqual(once, dialect.Translate(once), "もう一度変換しても重ねない");
		}
	}

	[TestMethod]
	public void A08_MariaDBは1文字指定のltrimを写像する() {
		Assert.AreEqual("TRIM(LEADING '/' FROM a || b)", SqlDialects.Maria.Translate("ltrim(a || b, '/')"));
		Assert.AreEqual("TRIM(TRAILING '/' FROM a)", SqlDialects.Maria.Translate("rtrim(a, '/')"));
		// 文字の集合を指定する形は意味が変わるため触らない。1引数は同じ意味
		Assert.AreEqual("ltrim(a, 'ab')", SqlDialects.Maria.Translate("ltrim(a, 'ab')"));
		Assert.AreEqual("ltrim(a)", SqlDialects.Maria.Translate("ltrim(a)"));
	}

	[TestMethod]
	public void A01_coalesceもJSONの値と数値の既定値は型を合わせる() {
		Assert.AreEqual("coalesce(nullif(((V)::jsonb ->> 'Su'),'')::numeric, 0)",
			SqlDialects.Postgre.Translate("COALESCE(json_extract(V,'$.Su'), 0)"));
		Assert.AreEqual("COALESCE(((V)::jsonb ->> 'Cd'), '')", SqlDialects.Postgre.Translate("COALESCE(json_extract(V,'$.Cd'), '')"));
	}

	[TestMethod]
	public void A02_入れ子のCASTも写像する() {
		Assert.AreEqual("select cast(cast(a as CHAR) as DOUBLE) from T",
			SqlDialects.Maria.Translate("select cast(cast(a as text) as real) from T"));
	}

	[TestMethod]
	public void A02_写像表に無い型は触らない() {
		const string sql = "select cast(a as varchar) from T";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A02_型に長さ指定がある場合は触らない() {
		const string sql = "select cast(a as decimal(10,2)) from T";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A02_PostgreSQLは文字列と小数のない整数のCASTを書き換えない() {
		const string sql = "select cast(a as text), cast(b as integer) from T";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
	}

	// ---- A03 予約語列名 ----

	[TestMethod]
	public void A03_PostgreSQLは予約語列名を小文字で引用する() {
		Assert.AreEqual("select s.\"offset\" from SummaryUriKake s",
			SqlDialects.Postgre.Translate("select s.Offset from SummaryUriKake s"));
	}

	[TestMethod]
	public void A03_MariaDBは予約語列名をバッククォートで引用する() {
		Assert.AreEqual("select s.`Offset` from SummaryUriKake s",
			SqlDialects.Maria.Translate("select s.Offset from SummaryUriKake s"));
	}

	[TestMethod]
	public void A06_引数2個以上のmaxminはGREATESTLEASTにし集約は変えない() {
		const string sql = "select max(a.Su), min(b), max(x - ifnull(y, 0), 0), min(p, q, r) from T";
		Assert.AreEqual("select max(a.Su), min(b), GREATEST(x - ifnull(y, 0), 0), LEAST(p, q, r) from T",
			SqlDialects.Maria.Translate(sql));
		Assert.AreEqual("select max(a.Su), min(b), GREATEST(x - coalesce(y, 0), 0), LEAST(p, q, r) from T",
			SqlDialects.Postgre.Translate(sql));
	}

	[TestMethod]
	public void A03_SQLiteの二重引用符の予約語列名も各DBの引用へ直す() {
		const string sql = "select IFNULL(s.\"Offset\", 0) AS \"Offset\", \"Name\" from SummaryUriKake s";
		// 予約語以外の二重引用符識別子は変えない
		Assert.AreEqual("select coalesce(s.\"offset\", 0) AS \"offset\", \"Name\" from SummaryUriKake s",
			SqlDialects.Postgre.Translate(sql));
		Assert.AreEqual("select IFNULL(s.`Offset`, 0) AS `Offset`, \"Name\" from SummaryUriKake s",
			SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A03_別名や裸の列名も引用する() {
		Assert.AreEqual("select 0 as `Offset`, sum(`Offset`) from T",
			SqlDialects.Maria.Translate("select 0 as Offset, sum(Offset) from T"));
	}

	[TestMethod]
	public void A03_LIMIT_OFFSET句のキーワードは引用しない() {
		Assert.AreEqual("select a from T limit 10 offset 20",
			SqlDialects.Maria.Translate("select a from T limit 10 offset 20"));
		Assert.AreEqual("select a from T limit 10 offset @1",
			SqlDialects.Maria.Translate("select a from T limit 10 offset @1"));
	}

	[TestMethod]
	public void A03_文字列リテラル内の予約語は引用しない() {
		const string sql = "select 'Offset' from T";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A03_OFFSETは直前の字句で判定する() {
		// 直前が数値・パラメータなら LIMIT ... OFFSET 句のキーワードなので引用しない
		Assert.AreEqual("LIMIT 10 OFFSET 5", SqlDialects.Maria.Translate("LIMIT 10 OFFSET 5"));
		Assert.AreEqual("LIMIT 10 OFFSET @p0", SqlDialects.Maria.Translate("LIMIT 10 OFFSET @p0"));
		// 直前が select / . / ( などなら列名なので引用する
		Assert.AreEqual("select `Offset` from T", SqlDialects.Maria.Translate("select Offset from T"));
		Assert.AreEqual("T.`Offset`", SqlDialects.Maria.Translate("T.Offset"));
		Assert.AreEqual("ifnull(`Offset`,0)", SqlDialects.Maria.Translate("ifnull(Offset,0)"));
	}

	// ---- A04 NULLS FIRST ----

	[TestMethod]
	public void A04_既定では無効なので書き換えない() {
		const string sql = "select a from T order by Code";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
	}

	[TestMethod]
	public void A04_有効時は単純な列参照にNULLS_FIRSTを付ける() {
		SqlDialectOptions.EnableNullsFirst = true;
		Assert.AreEqual("select a from T order by Code NULLS FIRST",
			SqlDialects.Postgre.Translate("select a from T order by Code"));
		Assert.AreEqual("select a from T order by Code NULLS FIRST, t.Name desc NULLS FIRST",
			SqlDialects.Postgre.Translate("select a from T order by Code, t.Name desc"));
	}

	[TestMethod]
	public void A04_有効時もLIMITより前で止まる() {
		SqlDialectOptions.EnableNullsFirst = true;
		Assert.AreEqual("select a from T order by Code NULLS FIRST limit 10",
			SqlDialects.Postgre.Translate("select a from T order by Code limit 10"));
	}

	[TestMethod]
	public void A04_有効時も式や関数呼び出しには付けない() {
		SqlDialectOptions.EnableNullsFirst = true;
		const string expression = "select a from T order by substr(a,1,4)";
		Assert.AreEqual(expression, SqlDialects.Postgre.Translate(expression));
		const string position = "select a from T order by 1";
		Assert.AreEqual(position, SqlDialects.Postgre.Translate(position));
	}

	[TestMethod]
	public void A04_既にNULLS指定がある項には付けない() {
		SqlDialectOptions.EnableNullsFirst = true;
		const string sql = "select a from T order by Code NULLS LAST";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
	}

	[TestMethod]
	public void A04_MariaDBには付けない() {
		SqlDialectOptions.EnableNullsFirst = true;
		const string sql = "select a from T order by Code";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	// ---- A05 group_concat ----

	[TestMethod]
	public void A05_PostgreSQLは2引数形をstring_aggにする() {
		Assert.AreEqual("select string_agg((X.Line)::text, ' / ') from T",
			SqlDialects.Postgre.Translate("select group_concat(X.Line, ' / ') from T"));
	}

	[TestMethod]
	public void A05_PostgreSQLは1引数形もstring_aggにする() {
		Assert.AreEqual("select string_agg((X.Line)::text, ',') from T",
			SqlDialects.Postgre.Translate("select group_concat(X.Line) from T"));
	}

	[TestMethod]
	public void A05_MariaDBは2引数形をSEPARATOR形にする() {
		Assert.AreEqual("select GROUP_CONCAT(X.Line SEPARATOR ' / ') from T",
			SqlDialects.Maria.Translate("select group_concat(X.Line, ' / ') from T"));
	}

	[TestMethod]
	public void A05_MariaDBは1引数形を書き換えない() {
		const string sql = "select group_concat(X.Line) from T";
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A05_MariaDBは1引数形を未対応構文として報告しない() {
		Assert.AreEqual(0, SqlDialects.Maria.Inspect("select group_concat(X.Line) from T").Count);
	}

	[TestMethod]
	public void A05_DISTINCT付きは変換しない() {
		// PostgreSQL は string_agg(DISTINCT X::text, sep) のようにDISTINCTがキャストの外へ出るため
		// 素直な写像にならない。壊れたSQLを作らず、未対応構文として報告する。
		const string sql = "select group_concat(distinct X.Line, ' / ') from T";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
		Assert.AreEqual(1, SqlDialects.Postgre.Inspect(sql).Count);
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A05_集約内ORDERBY付きは変換しない() {
		const string sql = "select group_concat(X.Line order by X.Line) from T";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
		Assert.AreEqual(1, SqlDialects.Postgre.Inspect(sql).Count);
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	[TestMethod]
	public void A05_括弧が続かない語は書き換えない() {
		const string sql = "select group_concat from T";
		Assert.AreEqual(sql, SqlDialects.Postgre.Translate(sql));
		Assert.AreEqual(sql, SqlDialects.Maria.Translate(sql));
	}

	// ---- 組み合わせ ----

	[TestMethod]
	public void 複数ルールが同一SQLへ適用される() {
		Assert.AreEqual("select coalesce(s.\"offset\", 0) from SummaryUriKake s",
			SqlDialects.Postgre.Translate("select ifnull(s.Offset, 0) from SummaryUriKake s"));
		Assert.AreEqual("select ifnull(cast(s.`Offset` as CHAR), '') from SummaryUriKake s",
			SqlDialects.Maria.Translate("select ifnull(cast(s.Offset as text), '') from SummaryUriKake s"));
	}

	[TestMethod]
	public void 対象構文が無いSQLは同一参照を返す() {
		const string sql = "select Id, Code from MasterTokui where Code >= @0 order by Code limit 100";
		Assert.IsTrue(ReferenceEquals(sql, SqlDialects.Postgre.Translate(sql)));
		Assert.IsTrue(ReferenceEquals(sql, SqlDialects.Maria.Translate(sql)));
	}
}
