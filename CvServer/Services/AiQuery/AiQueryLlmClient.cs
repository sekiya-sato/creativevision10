using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Net.Http.Headers;
using System.Text;

namespace CvServer.Services.AiQuery;

/// <summary>
/// AI照会の設定（appsettings の "AiQuery" セクション）。
/// Doc/spec/2026-10-19_AI-query_最小変更設計案.md §6.6
/// </summary>
public sealed class AiQueryOptions {
	public bool Enabled { get; set; }
	/// <summary>APIのベースURL（例 http://127.0.0.1:1234/v1、https://api.openai.com/v1、https://api.anthropic.com/v1）</summary>
	public string Endpoint { get; set; } = string.Empty;
	public string Model { get; set; } = string.Empty;
	/// <summary>空なら認証ヘッダを送らない（社内LLMはキーなし）</summary>
	public string ApiKey { get; set; } = string.Empty;
	public int TimeoutSeconds { get; set; } = 180;
	/// <summary>1往復あたりのLLM呼出し上限（情報取得ツールのやり取りを含む）</summary>
	public int MaxToolRounds { get; set; } = 8;
	/// <summary>SQL検査エラー時の修正依頼回数の上限</summary>
	public int MaxRepair { get; set; } = 2;
	/// <summary>LLMへ送る会話履歴の件数上限（直近から）</summary>
	public int MaxMessages { get; set; } = 20;
	/// <summary>業務辞書。相対パスはサーバ実行フォルダ基準（ビルドで CvServer/AiQueryDictionary.md を実行フォルダへコピー）</summary>
	public string DictionaryPath { get; set; } = "AiQueryDictionary.md";

	public static AiQueryOptions From(IConfiguration configuration) =>
		configuration.GetSection("AiQuery").Get<AiQueryOptions>() ?? new AiQueryOptions();
}

/// <summary>
/// AI照会のLLM接続境界。テストでは固定応答に差し替える。
/// クラウド接続は別実装として追加する（自動フォールバックはしない）。
/// </summary>
public interface IAiQueryLlm {
	/// <summary>
	/// ツール付きでチャット補完を1回呼び、assistant メッセージ（role / content / tool_calls）を返す。
	/// </summary>
	Task<JObject> ChatAsync(JArray messages, JArray tools, CancellationToken ct);
}

/// <summary>
/// OpenAI互換 Chat Completions（LM Studio・Ollama・llama.cpp server・vLLM 等）への接続。
/// 構造化応答はツール引数で受け取る（LM Studio は tools と response_format の同時指定を受け付けないため）。
/// 次の2社はホスト名で見分け、各社の標準APIへ変換して送る。
/// <list type="bullet">
/// <item>OpenAI（api.openai.com）: 推論モデルのツール呼出しが前提とする Responses API（/responses）</item>
/// <item>Anthropic（api.anthropic.com）: Messages API（/messages）。互換の /chat/completions は試験用の位置付けでキャッシュも効かない</item>
/// </list>
/// </summary>
public sealed class OpenAiCompatibleLlm(HttpClient httpClient, IConfiguration configuration, ILogger<OpenAiCompatibleLlm> logger) : IAiQueryLlm {

	/// <summary>推論を含む受信内容を、同じ要求の次の往復へそのまま戻すための控え（標準APIへ変換する2社だけで使う）</summary>
	const string RawOutput = "raw_output";
	/// <summary>Messages API の版。この版は temperature / top_p / top_k を全モデルで受け付けない</summary>
	const string AnthropicVersion = "2026-10-21";
	/// <summary>Messages API で必須の出力上限（推論分を含む）</summary>
	const int AnthropicMaxTokens = 16000;

	public async Task<JObject> ChatAsync(JArray messages, JArray tools, CancellationToken ct) {
		var options = AiQueryOptions.From(configuration);
		var host = Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) ? endpoint.Host : string.Empty;
		if (string.Equals(host, "api.openai.com", StringComparison.OrdinalIgnoreCase)) {
			return ParseResponses(await PostAsync(options, "/responses", BuildResponsesBody(options.Model, messages, tools), ct).ConfigureAwait(false));
		}
		if (string.Equals(host, "api.anthropic.com", StringComparison.OrdinalIgnoreCase)) {
			return ParseAnthropic(await PostAsync(options, "/messages", BuildAnthropicBody(options.Model, messages, tools), ct, isAnthropic: true).ConfigureAwait(false));
		}
		var body = new JObject {
			["model"] = options.Model,
			["messages"] = messages,
			["tools"] = tools,
			["tool_choice"] = "required",
			["stream"] = false,
			["temperature"] = 0.1,
		};
		var json = await PostAsync(options, "/chat/completions", body, ct).ConfigureAwait(false);
		if (json.SelectToken("choices[0].message") is not JObject message) {
			throw new InvalidOperationException($"AIの応答形式が不正です: {Truncate(json.ToString(Formatting.None))}");
		}
		// 推論過程は使わず、会話へも戻さない
		message.Remove("reasoning_content");
		return message;
	}

	async Task<JObject> PostAsync(AiQueryOptions options, string path, JObject body, CancellationToken ct, bool isAnthropic = false) {
		using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint.TrimEnd('/') + path) {
			Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"),
		};
		if (isAnthropic) {
			request.Headers.Add("anthropic-version", AnthropicVersion);
			if (!string.IsNullOrEmpty(options.ApiKey)) request.Headers.Add("x-api-key", options.ApiKey);
		}
		else if (!string.IsNullOrEmpty(options.ApiKey)) {
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
		}
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));

		using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
		var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode) {
			logger.LogWarning("AI照会 LLM応答エラー Status={Status} Body={Body}", (int)response.StatusCode, Truncate(text));
			throw new InvalidOperationException($"AIの応答がエラーでした（HTTP {(int)response.StatusCode}）: {Truncate(text)}");
		}
		return JObject.Parse(text);
	}

	/// <summary>Chat Completions 形式の messages / tools を Responses API の要求へ変換する。temperature は推論モデルが受け付けないため送らない。</summary>
	static JObject BuildResponsesBody(string model, JArray messages, JArray tools) {
		var input = new JArray();
		foreach (var message in messages.OfType<JObject>()) {
			if (message[RawOutput] is JArray output) {
				// 推論項目は対応する function_call と一緒に戻す必要があるため、受け取った項目をそのまま渡す
				foreach (var item in output) input.Add(item.DeepClone());
			}
			else if (message.Value<string>("role") == "tool") {
				input.Add(new JObject {
					["type"] = "function_call_output",
					["call_id"] = message.Value<string>("tool_call_id"),
					["output"] = message.Value<string>("content"),
				});
			}
			else {
				input.Add(new JObject { ["role"] = message["role"], ["content"] = message["content"] });
			}
		}
		return new JObject {
			["model"] = model,
			["input"] = input,
			["tools"] = new JArray(tools.OfType<JObject>().Select(tool => new JObject {
				["type"] = "function",
				["name"] = tool.SelectToken("function.name"),
				["description"] = tool.SelectToken("function.description"),
				["parameters"] = tool.SelectToken("function.parameters"),
				// 省略可能な項目を持つ定義のため、厳密モードにしない
				["strict"] = false,
			})),
			["tool_choice"] = "required",
			// 会話をOpenAI側へ保存せず、推論の続きは暗号化項目で受け渡す
			["store"] = false,
			["include"] = new JArray("reasoning.encrypted_content"),
		};
	}

	/// <summary>Responses API の応答を、呼出元が扱う assistant メッセージ（content / tool_calls）へ戻す。</summary>
	static JObject ParseResponses(JObject json) {
		if (json["error"] is JObject error) {
			throw new InvalidOperationException($"AIの応答がエラーでした: {Truncate(error.Value<string>("message") ?? string.Empty)}");
		}
		if (json["output"] is not JArray output) {
			throw new InvalidOperationException($"AIの応答形式が不正です: {Truncate(json.ToString(Formatting.None))}");
		}
		if (json.Value<string>("status") is string status && status != "completed") {
			// 途中で切れたツール引数を実行しない
			throw new InvalidOperationException($"AIの応答が途中で終わりました（{status} {json.SelectToken("incomplete_details.reason")}）");
		}
		var items = output.OfType<JObject>().ToList();
		var message = new JObject {
			["role"] = "assistant",
			["content"] = string.Concat(items.Where(x => x.Value<string>("type") == "message")
				.SelectMany(x => x["content"]?.OfType<JObject>() ?? [])
				.Select(x => x.Value<string>("text") ?? x.Value<string>("refusal"))),
			[RawOutput] = output,
		};
		var calls = new JArray(items.Where(x => x.Value<string>("type") == "function_call").Select(x => new JObject {
			["id"] = x["call_id"],
			["type"] = "function",
			["function"] = new JObject { ["name"] = x["name"], ["arguments"] = x["arguments"] },
		}));
		if (calls.Count > 0) {
			message["tool_calls"] = calls;
		}
		return message;
	}

	/// <summary>Chat Completions 形式の messages / tools を Messages API の要求へ変換する。</summary>
	static JObject BuildAnthropicBody(string model, JArray messages, JArray tools) {
		var system = new List<string>();
		var list = new JArray();
		JArray? toolResults = null;
		foreach (var message in messages.OfType<JObject>()) {
			var role = message.Value<string>("role");
			if (role == "tool") {
				// 並列に呼ばれたツールの結果は、1つの user メッセージへまとめて返す
				if (toolResults == null) {
					toolResults = [];
					list.Add(new JObject { ["role"] = "user", ["content"] = toolResults });
				}
				toolResults.Add(new JObject {
					["type"] = "tool_result",
					["tool_use_id"] = message.Value<string>("tool_call_id"),
					["content"] = message.Value<string>("content"),
				});
				continue;
			}
			toolResults = null;
			if (role == "system") {
				system.Add(message.Value<string>("content") ?? string.Empty);
			}
			else if (message[RawOutput] is JArray output) {
				// 推論ブロックは変更すると拒否されるため、受け取った内容をそのまま渡す（空の応答は送れないので除く）
				if (output.Count > 0) list.Add(new JObject { ["role"] = "assistant", ["content"] = output.DeepClone() });
			}
			else if (list.Count > 0 || role == "user") {
				// 会話は user から始める必要があるため、履歴を件数で切った結果の先頭の assistant は送らない
				list.Add(new JObject { ["role"] = role, ["content"] = message["content"] });
			}
		}
		var body = new JObject {
			["model"] = model,
			["max_tokens"] = AnthropicMaxTokens,
			["messages"] = list,
			["tools"] = new JArray(tools.OfType<JObject>().Select(tool => new JObject {
				["name"] = tool.SelectToken("function.name"),
				["description"] = tool.SelectToken("function.description"),
				["input_schema"] = tool.SelectToken("function.parameters"),
			})),
			// 現行モデルはツールの強制（any）を拒否する。ツールで返さなかったときは呼出元が催促する
			["tool_choice"] = new JObject { ["type"] = "auto" },
			// 往復ごとに再送する規則・業務辞書・表定義をキャッシュから読ませる
			["cache_control"] = new JObject { ["type"] = "ephemeral" },
		};
		if (system.Count > 0) {
			body["system"] = string.Join("\n", system);
		}
		return body;
	}

	/// <summary>Messages API の応答を、呼出元が扱う assistant メッセージ（content / tool_calls）へ戻す。</summary>
	static JObject ParseAnthropic(JObject json) {
		if (json["content"] is not JArray content) {
			throw new InvalidOperationException($"AIの応答形式が不正です: {Truncate(json.ToString(Formatting.None))}");
		}
		var stop = json.Value<string>("stop_reason");
		if (stop is not ("tool_use" or "end_turn")) {
			// 拒否（refusal）・上限到達（max_tokens）等では、途中で切れたツール引数を実行しない
			throw new InvalidOperationException($"AIの応答が途中で終わりました（{stop} {json.SelectToken("stop_details.category")}）");
		}
		var blocks = content.OfType<JObject>().ToList();
		var message = new JObject {
			["role"] = "assistant",
			["content"] = string.Concat(blocks.Where(x => x.Value<string>("type") == "text").Select(x => x.Value<string>("text"))),
			[RawOutput] = content,
		};
		var calls = new JArray(blocks.Where(x => stop == "tool_use" && x.Value<string>("type") == "tool_use").Select(x => new JObject {
			["id"] = x["id"],
			["type"] = "function",
			["function"] = new JObject { ["name"] = x["name"], ["arguments"] = x["input"]?.ToString(Formatting.None) ?? "{}" },
		}));
		if (calls.Count > 0) {
			message["tool_calls"] = calls;
		}
		return message;
	}

	static string Truncate(string text) => text.Length <= 500 ? text : text[..500] + "…";
}
