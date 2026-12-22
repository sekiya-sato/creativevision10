using CodeShare;
using CvAsset;
using CvBase;
using CvDomainLogic;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using ProtoBuf.Grpc;
using System.Security.Claims;

namespace CvServer.Services;

/// <summary>
/// HHTターミナル（WebAssembly）の受け口。ブラウザへ公開するのはこのサービスだけにする。
/// 受信データは TranVulcanHht に登録するだけで、伝票への変換は「HHTデータ更新」で行う。
/// </summary>
[Authorize]
public sealed class HhtTerminalService(ExDatabase db, LoginService loginService,
	ILogger<HhtTerminalService> logger) : IHhtTerminalService {

	[AllowAnonymous]
	public async Task<HhtLoginReply> LoginAsync(HhtLoginRequest request, CallContext context = default) {
		if (string.IsNullOrWhiteSpace(request.LoginId) || string.IsNullOrEmpty(request.Password)) {
			return new HhtLoginReply { Result = -1 };
		}
		var now = DateTime.Now;
		var remoteIp = context.ServerCallContext?.GetHttpContext().Connection.RemoteIpAddress?.ToString() ?? string.Empty;
		var reply = await loginService.LoginAsync(new LoginRequest {
			LoginId = request.LoginId,
			Name = $"CV HHT ユーザ {now:yyyy/MM/dd HH:mm:ss}",
			CryptPassword = Common.EncryptLoginRequest(request.Password, now),
			LoginDate = now,
			Info = Common.SerializeObject(new { IpAddress = remoteIp, MacAddress = string.Empty, Machine = "HHTWEB", User = request.LoginId, OsVer = string.Empty }),
		}, context);
		return new HhtLoginReply { Result = reply.Result, Token = reply.Result == 0 ? reply.JwtMessage : string.Empty };
	}

	public Task<HhtMasterReply> GetMastersAsync(HhtMasterRequest request, CallContext context = default) =>
		Task.FromResult(new HhtMasterReply { Items = [.. new HhtProcess(db).CreateMaster().Select(ParseMasterLine).OfType<HhtMasterItem>()] });

	public Task<HhtLastSerialReply> GetLastSerialAsync(HhtLastSerialRequest request, CallContext context = default) {
		EnsureHhtNo(request.HhtNo);
		return Task.FromResult(new HhtLastSerialReply { LastSerial = FetchLastSerial(request.HhtNo) });
	}

	public Task<HhtItemReply> LookupItemAsync(HhtItemRequest request, CallContext context = default) {
		var upper = request.Barcode.Trim();
		var lower = request.Barcode2.Trim();
		if (upper.Length is 0 or > 13 || lower.Length > 13) return Task.FromResult(new HhtItemReply());
		// HHTデータ更新（HhtProcess.ResolveSku）と同じ条件で1件に決まるものだけを返す
		var skus = lower.Length > 0
			? db.Fetch<DerivedShohinColSiz>("where Jan1=@0 and Jan2=@1", upper, lower)
			: db.Fetch<DerivedShohinColSiz>("where Jan1=@0 or Jan2=@0 or Jan3=@0", upper);
		if (skus.Count != 1) return Task.FromResult(new HhtItemReply { Multiple = skus.Count > 1 });
		var sku = skus[0];
		var product = db.FirstOrDefault<MasterShohin>("where Id=@0", sku.Id_Shohin);
		if (product == null) return Task.FromResult(new HhtItemReply());
		var (taisho, targetCode) = JodaiTargetOf(request);
		var targetId = targetCode.Length > 0 ? db.FirstOrDefault<MasterTokui>("where Code=@0", targetCode)?.Id ?? 0 : 0;
		var day = HhtRecordRule.IsYmd(request.DenDay) ? request.DenDay : DateTime.Today.ToString("yyyyMMdd");
		return Task.FromResult(new HhtItemReply {
			Found = true,
			ProductCode = product.Code,
			ProductName = product.Name,
			ColorName = sku.Mei_Col,
			SizeName = sku.Mei_Siz,
			UnitPrice = new JodaiDb(db).ResolveJodai(product.Id, taisho, targetId, day),
		});
	}

	/// <summary>上代の適用対象。HHTデータ更新（HhtProcess.ResolveJodaiAxis）と同じ規則にする。</summary>
	private static (EnumJodaiTaisho Taisho, string Code) JodaiTargetOf(HhtItemRequest request) => request.Type0 switch {
		1 or 2 => (EnumJodaiTaisho.Tenpo, request.ShopCode.Trim()),
		9 or 10 => (EnumJodaiTaisho.Honbu, request.ToriSaki.Trim()),
		_ => (EnumJodaiTaisho.Honbu, string.Empty),
	};

	public Task<HhtSendReply> SendRecordsAsync(HhtSendRequest request, CallContext context = default) {
		EnsureHhtNo(request.HhtNo);
		if (ValidateSend(request) is string error) {
			return Task.FromResult(new HhtSendReply { Result = HhtSendResult.Invalid, Message = error });
		}

		// 受信済みの確認と登録を同じトランザクションに入れ、同時に届いた再送でも二重に登録しない
		db.BeginTransaction(System.Data.IsolationLevel.Serializable);
		try {
			var reply = Register(request, LoginIdOf(context));
			db.CompleteTransaction();
			logger.LogInformation("HHT送信 HhtNo={HhtNo} Terminal={Terminal} 結果={Result} 登録={Inserted} 受信済み={Already} 重複={Conflicts}",
				request.HhtNo, request.TerminalId, reply.Result, reply.Inserted, reply.AlreadyReceived, reply.ConflictSerials.Count);
			return Task.FromResult(reply);
		}
		catch {
			db.AbortTransaction();
			throw;
		}
	}

	private HhtSendReply Register(HhtSendRequest request, string loginId) {
		// 受信済みは、内容ではなく「端末・伝票番号・シリアル」で判定する。
		// 応答が失われた後に本部がエラー修正で内容を直しても、再送で二重に登録しない
		var received = db.Fetch<TranVulcanHht>("where BackupFileName between @0 and @1",
				FileNameOf(request, request.Records.Min(x => x.Slip)), FileNameOf(request, request.Records.Max(x => x.Slip)))
			.Select(x => (x.BackupFileName, x.Serial)).ToHashSet();
		var pending = request.Records.Where(x => !received.Contains((FileNameOf(request, x.Slip), x.Serial))).ToList();
		var reply = new HhtSendReply { AlreadyReceived = request.Records.Count - pending.Count };
		if (pending.Count == 0) return reply;

		var sameDays = db.Fetch<TranVulcanHht>("where HhtNo=@0 and DenDay in (@1)", request.HhtNo, pending.Select(x => x.DenDay).Distinct().ToList());
		var usedKeys = sameDays.Select(x => (x.Type0, x.DenDay, x.Shop, x.Serial)).ToHashSet();
		var conflicts = pending.Where(x => usedKeys.Contains(KeyOf(x))).Select(x => x.Serial).ToList();
		if (conflicts.Count > 0) {
			return new HhtSendReply {
				Result = HhtSendResult.SerialConflict,
				Message = $"HTNO {request.HhtNo:D3} のシリアルが受信済みデータと重複しています",
				ConflictSerials = conflicts,
				UsedSerials = [.. sameDays.Select(x => x.Serial).Distinct()],
			};
		}
		db.InsertBulk(CreateRows(request, pending, loginId));
		reply.Inserted = pending.Count;
		return reply;
	}

	private static string? ValidateSend(HhtSendRequest request) {
		if (request.TerminalId.Length is 0 or > 32 || !request.TerminalId.All(char.IsAsciiLetterOrDigit)) return "端末IDが不正です";
		if (request.Records.Count == 0) return "送信データがありません";
		if (request.Records.Count > HhtRecordRule.MaxRecords) return $"一度に送信できるのは{HhtRecordRule.MaxRecords}件までです";
		foreach (var record in request.Records) {
			if (HhtRecordRule.Validate(record) is string error) return $"シリアル{record.Serial}: {error}";
		}
		return request.Records.GroupBy(KeyOf).FirstOrDefault(g => g.Count() > 1) is { } duplicate
			? $"シリアル{duplicate.First().Serial}が送信データ内で重複しています"
			: null;
	}

	/// <summary>
	/// 送信行を TranVulcanHht にする。変換処理は BackupFileName を伝票の区切りに含むので、伝票ごとに名前を分ける。
	/// </summary>
	private static List<TranVulcanHht> CreateRows(HhtSendRequest request, List<HhtRecord> records, string loginId) {
		var rows = new List<TranVulcanHht>(records.Count);
		var vdate = Common.GetVdate();
		foreach (var slip in records.GroupBy(x => x.Slip)) {
			var fileName = FileNameOf(request, slip.Key);
			var count = slip.Count();
			rows.AddRange(slip.Select((record, index) => new TranVulcanHht {
				Vdc = vdate,
				Vdu = vdate,
				Type0 = record.Type0,
				HhtNo = request.HhtNo,
				Serial = record.Serial,
				DenDay = record.DenDay,
				Shop = record.Shop,
				Tanto = record.Tanto,
				HanKubun = record.HanKubun,
				DenNo = record.DenNo,
				Jan1 = record.Jan1,
				Jan2 = record.Jan2,
				Su = record.Su,
				Tanka = record.Tanka,
				ToriSaki = record.ToriSaki,
				KakeRitsu = record.KakeRitsu,
				TotalCnt = count,
				BackupFileName = fileName,
				LineNo = index + 1,
				ComputerName = $"HHTWEB-{request.TerminalId}",
				UserName = loginId,
			}));
		}
		return rows;
	}

	/// <summary>端末と端末内の伝票番号から決まる名前。再送でも同じ値になる。</summary>
	private static string FileNameOf(HhtSendRequest request, int slip) => $"HHTWEB_{request.TerminalId}_{slip:D8}.txt";

	/// <summary>認証済みトークンのログインID。端末の申告は使わない。</summary>
	private string LoginIdOf(CallContext context) =>
		long.TryParse(context.ServerCallContext?.GetHttpContext().User.FindFirstValue(ClaimTypes.SerialNumber), out var id)
			? db.FirstOrDefault<SysLogin>("where Id=@0", id)?.LoginId ?? string.Empty
			: string.Empty;

	private int FetchLastSerial(int hhtNo) =>
		db.FirstOrDefault<TranVulcanHht>("where HhtNo=@0 order by Id desc limit 1", hhtNo)?.Serial ?? 0;

	private static void EnsureHhtNo(int hhtNo) {
		if (hhtNo is < 1 or > HhtRecordRule.MaxHhtNo) throw new RpcException(new Status(StatusCode.InvalidArgument, "HTNOは1～999で指定してください。"));
	}

	/// <summary>HHTデータ更新の重複判定（E016）からHTNOを除いたもの。</summary>
	private static (int, string, string, int) KeyOf(HhtRecord record) => (record.Type0, record.DenDay, record.Shop, record.Serial);

	/// <summary>HHTマスタCSV（"区分","コード","名称","略称","*"）の1行。名称中の引用符は出力側で空白になっている。</summary>
	private static HhtMasterItem? ParseMasterLine(string line) {
		var fields = line.Trim().Trim('"').Split("\",\"");
		if (fields.Length != 5) return null;
		// 社員コードは「6桁＋空白＋_」で出力される
		var code = fields[0] == "TAN" ? fields[1].Split(' ')[0] : fields[1].Trim();
		return code.Length == 0 ? null : new HhtMasterItem { Kubun = fields[0], Code = code, Name = fields[2].Trim() };
	}
}
