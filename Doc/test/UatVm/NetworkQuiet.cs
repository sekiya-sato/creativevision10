using System.Diagnostics;

namespace UatVm;

/// <summary>
/// クライアントの通信が落ち着くまで待つ。
/// <para>
/// 明細の税区分や伝票の詳細は、画面の操作とは別にサーバから取得される。固定時間で待つと、DBが遠い・遅い環境では
/// 取得前に次の操作へ進んでしまうため、送信中のHTTP要求がない状態が一定時間続くことを条件にする。
/// </para>
/// </summary>
public static class NetworkQuiet {
	static int _active;
	static long _lastChange = Stopwatch.GetTimestamp();
	static ActivityListener? _listener;

	/// <summary>監視を始める。最初の要求より前に呼ぶ</summary>
	public static void Start() {
		if (_listener != null) return;
		_listener = new ActivityListener {
			ShouldListenTo = source => source.Name == "System.Net.Http",
			Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData,
			ActivityStarted = _ => { Interlocked.Increment(ref _active); Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp()); },
			ActivityStopped = _ => { Interlocked.Decrement(ref _active); Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp()); },
		};
		ActivitySource.AddActivityListener(_listener);
	}

	/// <summary>送信中の要求がない状態が <paramref name="quietMs"/> ミリ秒続くまで待つ。呼んだ時点から最低でも同じ時間は待つ</summary>
	public static async Task WaitAsync(int quietMs, int timeoutMs = 120_000) {
		if (_listener == null) throw new InvalidOperationException("NetworkQuiet.Start が呼ばれていません。");
		var started = Stopwatch.GetTimestamp();
		while (true) {
			var last = Math.Max(started, Interlocked.Read(ref _lastChange));
			if (Volatile.Read(ref _active) <= 0 && Stopwatch.GetElapsedTime(last).TotalMilliseconds >= quietMs) return;
			if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > timeoutMs) throw new TimeoutException($"通信が {timeoutMs}ms 以内に落ち着きませんでした（送信中 {_active} 件）。");
			await Task.Delay(50);
		}
	}
}
