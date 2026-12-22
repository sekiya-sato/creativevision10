using CodeShare;
using CvBase;
using CvBaseSqlite;
using CvServer.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

namespace TestHht;

[TestClass]
public class HhtTerminalServiceTests {
	/// <summary>テストごとの一時ファイルDB。接続ごとに独立したトランザクションを張れる。</summary>
	private sealed class TestDb : IDisposable {
		private readonly string _path = Path.Combine(Path.GetTempPath(), $"testhht-{Guid.NewGuid():N}.db");
		private readonly List<SqliteConnection> _connections = [];
		public ExDatabase Database { get; }

		public TestDb() {
			Database = Connect();
			Database.CreateTable<TranVulcanHht>();
			Database.CreateTable<MasterTokui>();
			Database.CreateTable<MasterShiire>();
			Database.CreateTable<MasterShain>();
			Database.CreateTable<MasterMeisho>();
			Database.CreateTable<MasterShohin>();
			Database.CreateTable<DerivedShohinColSiz>();
			Database.CreateTable<DerivedJodai>();
		}

		public List<TranVulcanHht> Rows => Database.Fetch<TranVulcanHht>("order by Id");

		private ExDatabase Connect() {
			var connection = new SqliteConnection($"Data Source={_path};Pooling=False");
			connection.Open();
			_connections.Add(connection);
			return new ExDatabaseSqlite(connection);
		}

		public HhtTerminalService CreateService(bool newConnection = false) {
			var db = newConnection ? Connect() : Database;
			var login = new LoginService(NullLogger<LoginService>.Instance, new ConfigurationBuilder().Build(), new TestEnvironment(), new HttpContextAccessor(), db);
			return new HhtTerminalService(db, login, NullLogger<HhtTerminalService>.Instance);
		}

		public void Dispose() {
			foreach (var connection in _connections) connection.Dispose();
			File.Delete(_path);
		}
	}

	private sealed class TestEnvironment : IWebHostEnvironment {
		public string ApplicationName { get; set; } = "TestHost";
		public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
		public string WebRootPath { get; set; } = ".";
		public string EnvironmentName { get; set; } = "Development";
		public string ContentRootPath { get; set; } = ".";
		public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
	}

	private readonly TestDb _db = new();

	[TestCleanup]
	public void Cleanup() => _db.Dispose();

	private static HhtRecord Record(int serial, int slip = 1, int hanKubun = 0, int su = 1) => new() {
		Type0 = 1,
		Serial = serial,
		Slip = slip,
		DenDay = "20261222",
		Shop = "0001",
		Tanto = "000001",
		HanKubun = hanKubun,
		Jan1 = "4901234567894",
		Su = su,
		Tanka = 1000,
	};

	private static HhtSendRequest Request(params HhtRecord[] records) =>
		new() { HhtNo = 11, TerminalId = "abc123", Records = [.. records] };

	[TestMethod]
	public async Task 送信_販売区分0を保ち伝票ごとにファイル名を分ける() {
		var reply = await _db.CreateService().SendRecordsAsync(Request(Record(1), Record(2), Record(3, slip: 2, su: -4)));

		Assert.AreEqual(HhtSendResult.Ok, reply.Result);
		Assert.AreEqual(3, reply.Inserted);
		var rows = _db.Rows;
		Assert.IsTrue(rows.All(x => x.HanKubun == 0 && x.HhtNo == 11 && x.ComputerName == "HHTWEB-abc123" && x.Vdc > 0 && x.Vdu == x.Vdc));
		Assert.AreEqual(rows[0].BackupFileName, rows[1].BackupFileName);
		Assert.AreNotEqual(rows[0].BackupFileName, rows[2].BackupFileName);
		CollectionAssert.AreEqual(new[] { 1, 2, 1 }, rows.Select(x => x.LineNo).ToArray());
		CollectionAssert.AreEqual(new[] { 2, 2, 1 }, rows.Select(x => x.TotalCnt).ToArray());
		Assert.AreEqual(-4, rows[2].Su);
	}

	[TestMethod]
	public async Task 再送_登録済みの行は増えず残りだけ登録する() {
		var service = _db.CreateService();
		await service.SendRecordsAsync(Request(Record(1), Record(2)));
		var reply = await service.SendRecordsAsync(Request(Record(1), Record(2), Record(3)));

		Assert.AreEqual(HhtSendResult.Ok, reply.Result);
		Assert.AreEqual(1, reply.Inserted);
		Assert.AreEqual(2, reply.AlreadyReceived);
		CollectionAssert.AreEqual(new[] { 1, 2, 3 }, _db.Rows.Select(x => x.Serial).ToArray());
	}

	[TestMethod]
	public async Task 別々の接続から同時に再送されても_1回だけ登録する() {
		var services = Enumerable.Range(0, 6).Select(_ => _db.CreateService(newConnection: true)).ToList();
		using var start = new Barrier(services.Count);
		var replies = await Task.WhenAll(services.Select(service => Task.Factory.StartNew(() => {
			start.SignalAndWait();
			return service.SendRecordsAsync(Request(Record(1), Record(2)));
		}, TaskCreationOptions.LongRunning).Unwrap()));

		Assert.AreEqual(2, replies.Sum(x => x.Inserted));
		Assert.HasCount(2, _db.Rows);
	}

	[TestMethod]
	[DataRow("terminal")]
	[DataRow("slip")]
	public async Task 別の行とシリアルが重なったら_同じ内容でも1件も登録しない(string difference) {
		var service = _db.CreateService();
		await service.SendRecordsAsync(Request(Record(1)));
		var request = Request(Record(1, slip: difference == "slip" ? 2 : 1), Record(2, slip: 2));
		if (difference == "terminal") request.TerminalId = "other";
		var reply = await service.SendRecordsAsync(request);

		Assert.AreEqual(HhtSendResult.SerialConflict, reply.Result);
		CollectionAssert.AreEqual(new[] { 1 }, reply.ConflictSerials);
		CollectionAssert.AreEqual(new[] { 1 }, reply.UsedSerials);
		Assert.HasCount(1, _db.Rows);
		Assert.AreEqual(1, (await service.GetLastSerialAsync(new HhtLastSerialRequest { HhtNo = 11 })).LastSerial);
		Assert.AreEqual(0, (await service.GetLastSerialAsync(new HhtLastSerialRequest { HhtNo = 12 })).LastSerial);
	}

	[TestMethod]
	public async Task 本部が内容を直した後の再送は_受信済みとして扱う() {
		var service = _db.CreateService();
		await service.SendRecordsAsync(Request(Record(1), Record(2)));
		_db.Database.Execute("update TranVulcanHht set Jan1='4901234567900', Shop='0002', DenDay='20261221' where Serial=1");
		var reply = await service.SendRecordsAsync(Request(Record(1), Record(2)));

		Assert.AreEqual((HhtSendResult.Ok, 0, 2), (reply.Result, reply.Inserted, reply.AlreadyReceived));
		Assert.HasCount(2, _db.Rows);
	}

	[TestMethod]
	public async Task 登録の途中で失敗したら_1件も残さず再送できる() {
		var service = _db.CreateService();
		_db.Database.Execute("create trigger fail_second before insert on TranVulcanHht when NEW.Serial=2 begin select raise(abort, 'test'); end");
		await Assert.ThrowsAsync<Exception>(() => service.SendRecordsAsync(Request(Record(1), Record(2))));
		Assert.IsEmpty(_db.Rows);

		_db.Database.Execute("drop trigger fail_second");
		Assert.AreEqual(2, (await service.SendRecordsAsync(Request(Record(1), Record(2)))).Inserted);
	}

	[TestMethod]
	public async Task 不正な行があれば_1件も登録しない() {
		var service = _db.CreateService();
		var badDay = Record(2);
		badDay.DenDay = "2026' or 1=1";
		foreach (var request in new[] {
			Request(Record(1), badDay),
			Request(Record(1), Record(1)),
			Request(),
			Request(Record(1)) with { TerminalId = "a'b" },
		}) {
			Assert.AreEqual(HhtSendResult.Invalid, (await service.SendRecordsAsync(request)).Result);
		}
		await Assert.ThrowsExactlyAsync<RpcException>(() => service.SendRecordsAsync(Request(Record(1)) with { HhtNo = 1000 }));
		Assert.IsEmpty(_db.Rows);
	}

	[TestMethod]
	public async Task 商品照会_未登録と登録済みを区別する() {
		var service = _db.CreateService();
		Assert.IsFalse((await service.LookupItemAsync(new HhtItemRequest { Barcode = "4901234567894", ShopCode = "0001" })).Found);
		Assert.IsFalse((await service.LookupItemAsync(new HhtItemRequest { Barcode = "49012345678941" })).Found);

		var shohin = new MasterShohin { Code = "P1", Name = "シャツ", TankaJodai = 1200 };
		_db.Database.Insert(shohin);
		_db.Database.Insert(new DerivedShohinColSiz { Id_Shohin = shohin.Id, Code = "P1", Jan1 = "4901234567894", Mei_Col = "赤", Mei_Siz = "M" });
		var reply = await service.LookupItemAsync(new HhtItemRequest { Barcode = "4901234567894", ShopCode = "0001" });
		Assert.AreEqual((true, "P1", "赤", "M", 1200), (reply.Found, reply.ProductCode, reply.ColorName, reply.SizeName, reply.UnitPrice));
	}

	[TestMethod]
	public async Task 商品照会_変換と同じ条件で特定し同じ対象の上代を返す() {
		var service = _db.CreateService();
		var shohin = new MasterShohin { Code = "P1", Name = "シャツ", TankaJodai = 1200 };
		_db.Database.Insert(shohin);
		_db.Database.Insert(new DerivedShohinColSiz { Id_Shohin = shohin.Id, Code = "P1", Jan1 = "U", Jan2 = "L1", Mei_Siz = "M" });
		_db.Database.Insert(new DerivedShohinColSiz { Id_Shohin = shohin.Id, Code = "P1", Jan1 = "U", Jan2 = "L2", Mei_Siz = "L" });
		_db.Database.Insert(new DerivedJodai { Id_Shohin = shohin.Id, TaishoType = (int)EnumJodaiTaisho.Tenpo, Id_Tenpo = 0, DayFrom = "20261201", DayTo = "20261231", Jodai = 800 });

		var single = await service.LookupItemAsync(new HhtItemRequest { Barcode = "U" });
		Assert.AreEqual((false, true), (single.Found, single.Multiple));
		Assert.IsFalse((await service.LookupItemAsync(new HhtItemRequest { Barcode = "U", Barcode2 = "L9" })).Found);
		async Task<(string, int)> Lookup(int type, string day) {
			var x = await service.LookupItemAsync(new HhtItemRequest { Barcode = "U", Barcode2 = "L2", Type0 = type, DenDay = day });
			return (x.SizeName, x.UnitPrice);
		}
		Assert.AreEqual(("L", 800), await Lookup(1, "20261222"));
		Assert.AreEqual(("L", 1200), await Lookup(1, "20261130"), "伝票日付で判定する");
		Assert.AreEqual(("L", 1200), await Lookup(9, "20261222"), "卸に店舗用の上代を使わない");
	}

	[TestMethod]
	public async Task マスタ_区分とコードと名称を取り出す() {
		_db.Database.Insert(new MasterShain { Code = "000012", Name = "山田" });
		_db.Database.Insert(new MasterTokui { Code = "0001", Name = "本店, 1F", TenType = 6, IsZaiko = 1 });
		var items = (await _db.CreateService().GetMastersAsync(new HhtMasterRequest())).Items.Select(x => $"{x.Kubun}/{x.Code}/{x.Name}").ToList();
		CollectionAssert.Contains(items, "TAN/000012/山田");
		CollectionAssert.Contains(items, "SOK/0001/本店, 1F");
	}
}
