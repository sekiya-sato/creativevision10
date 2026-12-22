using CodeShare;
using CvHhtWasm;
using CvHhtWasm.Core;
using CvHhtWasm.Services;
using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Terminal>("#app");
// 本アプリは CvServer が /hht/ で配信する。gRPC-Web も同じ場所の下にある
builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(builder.HostEnvironment.BaseAddress, new GrpcChannelOptions {
	HttpHandler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new HttpClientHandler()),
}));
builder.Services.AddSingleton<IHhtTerminalService>(sp => new HhtTerminalClient(sp.GetRequiredService<GrpcChannel>().CreateCallInvoker(),
	new Uri(builder.HostEnvironment.BaseAddress).AbsolutePath.TrimStart('/')));
builder.Services.AddSingleton<BrowserInterop>();
builder.Services.AddSingleton<IHhtStorage>(sp => sp.GetRequiredService<BrowserInterop>());
builder.Services.AddSingleton<HhtTerminal>();
builder.Services.AddSingleton<BarcodeDecoder>();
await builder.Build().RunAsync();
