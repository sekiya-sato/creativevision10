"""開発DBから軽量な試験用DBを作る。伝票・集計・履歴は表ごとに新しい1000件だけ写す。

  python slim_db.py <元DB> <出力DB>
元DBは読取専用で開く。出力先が既にあれば止める。
"""
import pathlib, sqlite3, sys

LIMITED = ("Tran", "Summary", "SysHist")
src, dst = sys.argv[1], pathlib.Path(sys.argv[2])
if dst.exists():
    sys.exit(f"出力先が既にあります: {dst}")
con = sqlite3.connect(dst, uri=True, isolation_level=None)
con.executescript("pragma journal_mode=off; pragma synchronous=off;")
con.execute("attach ? as src", (f"file:{pathlib.Path(src).resolve().as_posix()}?mode=ro",))
objects = con.execute("select type, name, sql from src.sqlite_master where sql is not null and name not like 'sqlite_%'").fetchall()
con.execute("begin")
for _, name, sql in (o for o in objects if o[0] == "table"):
    con.execute(sql)
    con.execute(f'insert into main."{name}" select * from src."{name}"' + (" order by rowid desc limit 1000" if name.startswith(LIMITED) else ""))
con.execute("delete from main.sqlite_sequence")
con.execute("insert into main.sqlite_sequence select * from src.sqlite_sequence")
for _, _, sql in (o for o in objects if o[0] != "table"):
    con.execute(sql)
con.execute("commit")
con.execute(f"pragma main.user_version={con.execute('pragma src.user_version').fetchone()[0]}")
con.close()
print(f"{dst} {dst.stat().st_size / 1024 / 1024:.0f}MB")
