#if PRINT_ENABLE
using jp.axissoft.printstream;
#endif


namespace CvPrints;

/// <summary>
/// PrintStreamのAPIを.NETから呼び出すためのアダプタークラス
/// </summary>
public class PrintAdapter : IPrintService {
	/// <summary>
	/// PrintStreamの実行(PDF)
	/// </summary>
	/// <param name="context"></param>
	/// <returns></returns>
	public async Task<PrintResult> ExecutePrintAsync(PrintContext context) {
#if PRINT_ENABLE
		// レガシーなJava同期処理を別スレッドで実行
		return await Task.Run(() => {
			// メソッド内でインスタンス化し、スレッドセーフを確保
			try {
				var writer = new FormWriter();
				if (!string.IsNullOrEmpty(context.BasePath))
					writer.setPath(new java.io.File(context.BasePath));
				writer.setDevice(FormWriter.PDF); // PDF固定
				writer.setForm(new java.io.File(context.FormPath));
				writer.setData(context.DataPath);
				if (!string.IsNullOrEmpty(context.OutputDir))
					writer.setSpool(new java.io.File(Path.GetFullPath(context.OutputDir)));
				writer.setFile(context.OutputFileName);

				// Java側の同期メソッドを実行
				writer.submit();

				return new PrintResult(true, context.OutputFileName);
			}
			catch (FormWriterException e) {
				// PrintStream固有のエラーハンドリング
				return new PrintResult(false, e.getMessage());
			}
			catch (Exception ex) {
				// .NETレイヤーのエラー
				return new PrintResult(false, ex.Message);
			}
		});
#elif RUPRINT_ENABLE
		// 互換エンジン ruprintstream（ライセンス登録は不要）
		return await Task.Run(() => {
			try {
				RuPrintStream.FormPrinter.Print(new RuPrintStream.PrintRequest(
					context.FormPath, context.DataPath, Path.Combine(context.OutputDir, context.OutputFileName)) {
					BasePath = string.IsNullOrEmpty(context.BasePath) ? null : context.BasePath,
				});
				return new PrintResult(true, context.OutputFileName);
			}
			catch (Exception ex) {
				return new PrintResult(false, ex.Message);
			}
		});
#else
		// PrintStream なし: data.txt を確認用の一覧 PDF にする
		return await Task.Run(() => {
			try {
				return SimpleListPdfWriter.Write(context);
			}
			catch (Exception ex) {
				return new PrintResult(false, ex.Message);
			}
		});
#endif
	}
	/// <summary>
	/// ライセンスの登録
	/// </summary>
	/// <param name="product"></param>
	/// <param name="serial"></param>
	/// <param name="key"></param>
	/// <returns></returns>
	public async Task<bool> RegisterLicenseAsync(string product, string serial, string key) {
#if PRINT_ENABLE
		return await Task.Run(() => {
			try {
				var writer = new FormWriter();
				return writer.registerLicense(product, serial, key);
			}
			catch (FormWriterException) {
				return false;
			}
			catch (Exception) {
				return false;
			}
		});
#else
		await Task.CompletedTask;
		return false;
#endif
	}
	/// <summary>
	/// ライセンス状態の確認
	/// </summary>
	/// <returns></returns>
	public async Task<List<PrintProduct>> CheckLicenseAsync() {
#if PRINT_ENABLE
		return await Task.Run(() => {
			List<PrintProduct> ret = [];
			try {
				var writer = new FormWriter();
				foreach (var item in writer.getProducts()) {
					ret.Add(new PrintProduct {
						Product = item,
						Status = writer.checkLicense(item)
					});
				}
				return ret;
			}
			catch (FormWriterException) {
				return ret;
			}
			catch (Exception) {
				return ret;
			}
		});
#else
		await Task.CompletedTask;
		return [];
#endif
	}
	/// <summary>
	/// ライセンスの登録
	/// </summary>
	/// <param name="product"></param>
	/// <param name="serial"></param>
	/// <param name="key"></param>
	/// <returns></returns>
	public async Task<bool> RegisterLicenseAsync(string product, string serialkey) {
#if PRINT_ENABLE
		return await Task.Run(() => {
			try {
				var writer = new FormWriter();
				var reg1 = serialkey.Split(',');
				if (reg1.Length >= 2) {
					return writer.registerLicense(product, reg1[0], reg1[1]);
				}
				return false;
			}
			catch (FormWriterException) {
				return false;
			}
			catch (Exception) {
				return false;
			}
		});
#else
		await Task.CompletedTask;
		return false;
#endif
	}

}
