using CodeShare;
using CvHhtWasm.Services;
using Grpc.Core;
using ProtoBuf.Grpc.Configuration;

namespace TestHht;

[TestClass]
public class HhtTerminalClientTests {
	/// <summary>送信内容を記録し、既定の応答を返す呼び出し先</summary>
	private sealed class RecordingInvoker : CallInvoker {
		public List<string> Methods { get; } = [];
		public byte[] Payload { get; private set; } = [];

		public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) {
			Methods.Add(method.FullName);
			Payload = method.RequestMarshaller.Serializer(request);
			return new AsyncUnaryCall<TResponse>(Task.FromResult(method.ResponseMarshaller.Deserializer([])), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });
		}

		public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
		public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
		public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
		public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
	}

	[TestMethod]
	public async Task 呼び出し先の名前が契約と一致する() {
		var invoker = new RecordingInvoker();
		var client = new HhtTerminalClient(invoker, "hht/");
		await client.LoginAsync(new());
		await client.GetMastersAsync(new());
		await client.GetLastSerialAsync(new());
		await client.LookupItemAsync(new());
		await client.SendRecordsAsync(new());

		Assert.IsTrue(ServiceBinder.Default.IsServiceContract(typeof(IHhtTerminalService), out var service));
		var expected = typeof(IHhtTerminalService).GetMethods().Select(x => {
			Assert.IsTrue(ServiceBinder.Default.IsOperationContract(x, out var name));
			return $"/hht/{service}/{name}";
		});
		CollectionAssert.AreEquivalent(expected.ToArray(), invoker.Methods);
	}

	[TestMethod]
	public async Task 送信内容は標準のシリアライザで元に戻る() {
		var invoker = new RecordingInvoker();
		var record = new HhtRecord { Type0 = 1, Serial = 5, Slip = 2, DenDay = "20261222", Shop = "0001", HanKubun = 0, Jan1 = "4901234567894", Su = -3, Tanka = 1990 };
		await new HhtTerminalClient(invoker).SendRecordsAsync(new HhtSendRequest { HhtNo = 7, TerminalId = "abc", Records = [record] });

		var restored = ProtoBuf.Serializer.Deserialize<HhtSendRequest>(new MemoryStream(invoker.Payload));
		Assert.AreEqual(7, restored.HhtNo);
		Assert.AreEqual(record, restored.Records.Single());
	}
}
