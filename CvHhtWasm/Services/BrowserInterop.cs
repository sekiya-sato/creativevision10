using CvHhtWasm.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace CvHhtWasm.Services;

/// <summary>ブラウザ機能（保存・キー入力・カメラ・音）の呼び出し。実体は wwwroot/js/hht.js</summary>
public sealed class BrowserInterop(IJSRuntime js) : IHhtStorage {
	private IJSObjectReference? _module;

	private async ValueTask<IJSObjectReference> ModuleAsync() => _module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/hht.js");

	public async ValueTask<string?> LoadAsync(string key) => await (await ModuleAsync()).InvokeAsync<string?>("load", key);

	public async ValueTask SaveAsync(string key, string value) => await (await ModuleAsync()).InvokeVoidAsync("save", key, value);

	/// <summary>この端末を使うタブを1つに限る。別のタブが使用中なら false</summary>
	public async Task<bool> AcquireLockAsync() => await (await ModuleAsync()).InvokeAsync<bool>("acquireLock");

	public async Task ListenKeysAsync<T>(DotNetObjectReference<T> target) where T : class => await (await ModuleAsync()).InvokeVoidAsync("listenKeys", target);

	/// <returns>ok / torch（ライト使用可） / 失敗時は理由</returns>
	public async Task<string> StartCameraAsync<T>(ElementReference video, DotNetObjectReference<T> target) where T : class =>
		await (await ModuleAsync()).InvokeAsync<string>("startCamera", video, target);

	public async Task StopCameraAsync() => await (await ModuleAsync()).InvokeVoidAsync("stopCamera");

	public async Task<bool> SetTorchAsync(bool on) => await (await ModuleAsync()).InvokeAsync<bool>("setTorch", on);

	public async Task BeepAsync(bool ok) => await (await ModuleAsync()).InvokeVoidAsync("beep", ok);
}
