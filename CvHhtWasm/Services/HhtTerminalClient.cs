using CodeShare;
using Grpc.Core;
using ProtoBuf.Grpc;
using ProtoBuf.Meta;

namespace CvHhtWasm.Services;

/// <summary>
/// CvServer の gRPC-Web クライアント。
/// protobuf-net.Grpc の CreateGrpcService は実行時に型を生成し、ブラウザの .NET ランタイムでは
/// 初期化に失敗するため、操作ごとの呼び出しを直接書く。
/// </summary>
/// <param name="pathPrefix">サービスの前に付くパス（例 hht/）</param>
public sealed class HhtTerminalClient(CallInvoker invoker, string pathPrefix = "") : IHhtTerminalService {
	/// <summary>サーバ側（code-first）が契約の型名から決めるサービス名</summary>
	public const string ServiceName = "CodeShare.HhtTerminalService";
	private static readonly RuntimeTypeModel Model = CreateModel();

	public Task<HhtLoginReply> LoginAsync(HhtLoginRequest request, CallContext context = default) => CallAsync<HhtLoginRequest, HhtLoginReply>("Login", request, context);
	public Task<HhtMasterReply> GetMastersAsync(HhtMasterRequest request, CallContext context = default) => CallAsync<HhtMasterRequest, HhtMasterReply>("GetMasters", request, context);
	public Task<HhtLastSerialReply> GetLastSerialAsync(HhtLastSerialRequest request, CallContext context = default) => CallAsync<HhtLastSerialRequest, HhtLastSerialReply>("GetLastSerial", request, context);
	public Task<HhtItemReply> LookupItemAsync(HhtItemRequest request, CallContext context = default) => CallAsync<HhtItemRequest, HhtItemReply>("LookupItem", request, context);
	public Task<HhtSendReply> SendRecordsAsync(HhtSendRequest request, CallContext context = default) => CallAsync<HhtSendRequest, HhtSendReply>("SendRecords", request, context);

	private Task<TReply> CallAsync<TRequest, TReply>(string name, TRequest request, CallContext context) where TRequest : class where TReply : class =>
		invoker.AsyncUnaryCall(new Method<TRequest, TReply>(MethodType.Unary, pathPrefix + ServiceName, name, CreateMarshaller<TRequest>(), CreateMarshaller<TReply>()),
			null, context.CallOptions, request).ResponseAsync;

	private static Marshaller<T> CreateMarshaller<T>() where T : class => Marshallers.Create(
		value => {
			using var stream = new MemoryStream();
			Model.Serialize(stream, value);
			return stream.ToArray();
		},
		data => (T)Model.Deserialize(new MemoryStream(data), null, typeof(T)));

	private static RuntimeTypeModel CreateModel() {
		var model = RuntimeTypeModel.Create();
		model.AutoCompile = false; // シリアライザの実行時コード生成も使わない
		return model;
	}
}
