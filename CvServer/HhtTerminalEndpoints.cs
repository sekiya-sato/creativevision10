using CvServer.Services;
using System.Threading.RateLimiting;

namespace CvServer;

/// <summary>
/// HHTターミナル（CvHhtWasm）の画面配信と gRPC-Web の受け口。どちらも /hht/ の下に置く。
/// </summary>
internal static class HhtTerminalEndpoints {
	private const string BasePath = "/hht";
	private const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; media-src 'self' blob:; object-src 'none'; frame-ancestors 'none'; base-uri 'self'";

	public static void AddHhtTerminal(this IServiceCollection services) {
		services.AddScoped<LoginService>();
		// パスワードの総当たりを防ぐため、HHTターミナルのログインだけIPごとに制限する
		services.AddRateLimiter(options => {
			options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
			options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
				context.Request.Path.StartsWithSegments(BasePath) && context.Request.Path.Value!.TrimEnd('/').EndsWith("/Login", StringComparison.OrdinalIgnoreCase)
					? RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
						_ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
					: RateLimitPartition.GetNoLimiter(string.Empty));
		});
	}

	/// <summary>認証・認可のミドルウェアより前に呼ぶ。</summary>
	public static void UseHhtTerminal(this WebApplication app) {
		app.Use((context, next) => {
			if (!context.Request.Path.StartsWithSegments(BasePath, out var rest)) return next(context);
			if (!rest.HasValue) {
				// 画面内の相対パスは /hht/ を基準にしている
				context.Response.Redirect("hht/");
				return Task.CompletedTask;
			}
			var headers = context.Response.Headers;
			headers.ContentSecurityPolicy = ContentSecurityPolicy;
			headers["Permissions-Policy"] = "camera=(self)";
			headers.XContentTypeOptions = "nosniff";
			return next(context);
		});
		app.UseRateLimiter();
		app.UseGrpcWeb();
	}

	public static void MapHhtTerminal(this WebApplication app) {
		app.MapGroup(BasePath).MapGrpcService<HhtTerminalService>().EnableGrpcWeb();
		app.MapStaticAssets();
		app.MapFallbackToFile(BasePath + "/{*path:nonfile}", "hht/index.html");
	}
}
