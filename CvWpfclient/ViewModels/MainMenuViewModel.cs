using CodeShare;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvAsset;
using CvBase;
using CvBase.Share;
using CvWpfclient.Helpers;
using CvWpfclient.Models;
using CvWpfclient.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TymeSolarDay = tyme.solar.SolarDay;

namespace CvWpfclient.ViewModels;

public partial class MainMenuViewModel : ObservableObject, IDisposable {
	private const string DefaultJmaWeatherAreaCode = "130000";
	private const string JmaWeatherOverviewBaseUrl = "https://www.jma.go.jp/bosai/forecast/data/overview_forecast/";
	private const string JmaWeatherForecastPageBaseUrl = "https://www.jma.go.jp/bosai/forecast/#area_type=offices&area_code=";
	private static readonly TimeSpan WeatherGrpcTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan JmaWeatherTimeout = TimeSpan.FromSeconds(15);

	[ObservableProperty]
	public partial ObservableCollection<MenuData> MenuItems { get; set; } = [];

	[ObservableProperty]
	public partial MenuData? SelectedMenu { get; set; }

	[ObservableProperty]
	[NotifyCanExecuteChangedFor(nameof(DoMenuCommand))]
	public partial bool CanOpenSelectedMenu { get; set; }

	[ObservableProperty]
	public partial string? SelectedMenuParentHeader { get; set; }

	partial void OnSelectedMenuChanged(MenuData? value) {
		SelectedMenuParentHeader = FindParentHeader(MenuItems, value);
		CanOpenSelectedMenu = value?.IsExecutable == true;
		AddFavoriteCommand.NotifyCanExecuteChanged();
		RemoveFavoriteCommand.NotifyCanExecuteChanged();
	}

	private static readonly ILogger _logger = new NLogExtender<MainMenuViewModel>();
	/// <summary>ログインユーザのメニュー実行可否。ログイン前・読込失敗時は全許可</summary>
	private MenuPermission _menuPermission = MenuPermission.AllowAll;
	/// <summary>お気に入りを保存するログインID（ログイン前は null）</summary>
	private string? _favoriteLoginId;
	private List<string> _favorites = [];
	/// <summary>お気に入りファイルが読めなかった。上書きしないよう追加・解除を止める</summary>
	private bool _favoritesBroken;

	[ObservableProperty]
	public partial string? StatusMessage { get; set; }

	[ObservableProperty]
	public partial string? ExpireDate { get; set; }

	[ObservableProperty]
	public partial string HeaderTitle { get; set; } = "Creative Vision 10";


	private DateTime _subStartTime = DateTime.Now;
	[ObservableProperty]
	public partial string SubTitle { get; set; } = ".NET10, gRPC, HTTP/2.0";

	[ObservableProperty]
	public partial string HolidayName { get; set; } = "";

	[ObservableProperty]
	public partial string SolarTerm { get; set; } = "";

	[ObservableProperty]
	public partial bool IsMenuReady { get; set; }

	[ObservableProperty]
	public partial string? CurrentDate { get; set; } // yy/MM/dd 用

	[ObservableProperty]
	public partial string? CurrentTime { get; set; } // HH:mm:ss 用

	[ObservableProperty]
	public partial string? CurrentTimeDay { get; set; } // 曜日部分

	[ObservableProperty]
	public partial string? CurrentTimeClock { get; set; } // 時刻部分

	[ObservableProperty]
	public partial SolidColorBrush? CurrentTimeDayForeground { get; set; } // 曜日色

	[ObservableProperty]
	public partial string? Kyureki { get; set; } // 旧暦表示用

	[ObservableProperty]
	public partial DateTime MoonDate { get; set; } = DateTime.Today; // 月相アイコンの表示日

	[ObservableProperty]
	public partial string MoonPhaseNote { get; set; } = ""; // 月相アイコンのツールチップ追記（旧暦）

	[ObservableProperty]
	public partial string FunctionToolTip { get; set; } = "バージョンアップ(F9) 環境設定(F10) リフレッシュトークン(F11) ログイン(F12)";

	private DispatcherTimer? _timer;
	private bool _disposed;
	private IReadOnlyList<HourlyForecast> _hourlyForecasts = [];

	private DateTime checkDate = DateTime.MinValue;
	private Dictionary<string, string>? _holidays;

	private System.Globalization.CultureInfo culture = new System.Globalization.CultureInfo("ja-JP");

	[ObservableProperty]
	public partial string ServerStatus { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string ClientStatus { get; set; } = string.Empty;


	[ObservableProperty]
	public partial InfoUser InfolocalUser { get; set; } = new InfoUser();
	[ObservableProperty]
	public partial InfoServer InfolocalServer { get; set; } = new InfoServer();

	public MainMenuViewModel() {
		App.ThemeService.ThemeChanged += OnThemeChanged;
		App.MainThemeService.MainThemeChanged += OnMainThemeChanged;
		UpdateForecastChart();
		UpdateMainThemeButtonLabel(App.MainThemeService.CurrentTheme);
	}

	private void OnThemeChanged(object? sender, AppTheme theme) {
		if (_disposed) {
			return;
		}
		OnPropertyChanged(nameof(ForecastChart));
	}

	private void OnMainThemeChanged(object? sender, MainTheme theme) {
		if (_disposed) {
			return;
		}
		UpdateMainThemeButtonLabel(theme);
	}

	public void Dispose() {
		if (_disposed) {
			return;
		}

		_disposed = true;
		App.ThemeService.ThemeChanged -= OnThemeChanged;
		App.MainThemeService.MainThemeChanged -= OnMainThemeChanged;
		_timer?.Stop();
		_timer = null;
		_weatherTimer?.Stop();
		_weatherTimer = null;
	}

	partial void OnInfolocalUserChanged(InfoUser value) {
		AppGlobal.StaticInfoUser = value;
		// ここに追加処理を書く
	}
	partial void OnInfolocalServerChanged(InfoServer value) {
		AppGlobal.StaticInfoServer = value;
	}
	[RelayCommand]
	private void Init() {
		if (IsMenuReady) {
			return;
		}

		MenuItems = (AppGlobal.DebugMode) ? MenuData.CreateDefault4Debug() : MenuData.CreateDefault();
		IsMenuReady = true;
		var window = ClientLib.GetActiveView(this);
		if (window != null) {
			startRect = window.RestoreBounds;
			var width = 360;
			var width2 = 740;
			menuonlyRect = new Rect() {
				Width = width,
				Height = 590,
				X = startRect.X + startRect.Width - width,
				Y = startRect.Y
			};
			smallRect = new Rect() {
				Width = width2,
				Height = 700,
				X = startRect.X + startRect.Width - width2,
				Y = startRect.Y
			};
		}
		StartClock();
		StartWeatherAndCalendar();
		_ = LoadHolidaysAsync();
		var now = DateTime.Now;
		ExpireDate = now.ToString("yyyy/MM/dd HH:mm");
		UpdateKyureki(now);

		InfolocalUser.OsVer = Environment.OSVersion.ToString();
		InfolocalUser.DotnetVer = Environment.Version.ToString();
		InfolocalUser.ComputerName = Environment.MachineName;
		InfolocalUser.UserName = Environment.UserName;
		InfolocalServer.Url = AppGlobal.Url;
		ClientStatus = $"アプリ開始時間 {_subStartTime.ToString("yyyy/MM/dd HH:mm")}\n{InfolocalUser.OsVer ?? "OS-version"}\nDOTNET {InfolocalUser.DotnetVer ?? "DOTNET-Version"}\nローカル名 {InfolocalUser.ComputerName} {InfolocalUser.UserName}\nLogin時間 {InfolocalUser.LoginTime ?? "??:??:??"}\nExpire時間 {InfolocalUser.ExpireTime ?? "??:??:??"}";
		// exe に書き込んだ製品版数（versions）を表示する
		var version = App.AppHost?.Services.GetRequiredService<IUpdateService>()?.GetCurrentVersion() ?? "Unknown";
		SubTitle += $"  Client Ver {version}";
		SetSubMessage();
	}

	void SetSubMessage() {
		var renewstr = $"接続先: {AppGlobal.Url} 開始:{_subStartTime.ToString("MM/dd HH:mm")}";
		StatusMessage = $"左側のメニューリストから選択し、ダブルクリックまたはEnterで実行してください。";
		ServerStatus = $"接続先 {AppGlobal.Url} \n製品名 {InfolocalServer.Product ?? "product"} {InfolocalServer.Version ?? "Version"}\nビルド日時 {InfolocalServer.BuildDate} {InfolocalServer.DotNetVersion ?? "DOTNET-Version"}\nサーバ開始 {InfolocalServer.StartTime}\nベースDir {InfolocalServer.BaseDir}\n{InfolocalServer.OsVersion ?? "OS-version"}\nローカル名 {InfolocalServer.MachineName}";
		ClientStatus = $"アプリ開始時間 {_subStartTime.ToString("yyyy/MM/dd HH:mm")}\n{InfolocalUser.OsVer ?? "OS-version"}\n.NET {InfolocalUser.DotnetVer ?? "DOTNET-Version"}\nローカル名   {InfolocalUser.ComputerName} {InfolocalUser.UserName}\nLogin 時間 {InfolocalUser.LoginTime ?? "??:??:??"}\nExpire時間 {InfolocalUser.ExpireTime ?? "??:??:??"}";
	}

	[RelayCommand]
	private void Exit() {
		if (MessageEx.ShowQuestionDialog("終了しますか？", owner: ClientLib.GetActiveView(this)) == MessageBoxResult.Yes) {
			ClientLib.Exit(this);
		}
	}

	[RelayCommand]
	private void WinMinimize() {
		var window = ClientLib.GetActiveView(this);
		if (window != null) {
			window.WindowState = WindowState.Minimized;
		}
	}
	[RelayCommand]
	private void WinMaximize() {
		var window = ClientLib.GetActiveView(this);
		if (window != null) {
			if (window.WindowState == WindowState.Maximized)
				window.WindowState = WindowState.Normal;
			else
				window.WindowState = WindowState.Maximized;
		}
	}
	Rect startRect = new Rect();
	Rect menuonlyRect = new Rect();
	Rect smallRect = new Rect();


	[RelayCommand]
	private void WinMenuOnly() {
		var window = ClientLib.GetActiveView(this);
		if (window != null && window.WindowState == WindowState.Normal) {
			if (window.Width <= menuonlyRect.Width) {
				(window.Left, window.Top, window.Width, window.Height) =
					(startRect.X, startRect.Y, startRect.Width, startRect.Height);
			}
			else {
				string fitPosition = AppGlobal.FitPosition;

				window.Left = fitPosition.Contains("Right")
					? SystemParameters.WorkArea.Width - menuonlyRect.Width
					: fitPosition.Contains("Left") ? 0 : menuonlyRect.X;

				window.Top = fitPosition.Contains("Bottom")
					? SystemParameters.WorkArea.Height - menuonlyRect.Height
					: fitPosition.Contains("Top") ? 0 : menuonlyRect.Y;

				window.Width = menuonlyRect.Width;
				window.Height = menuonlyRect.Height;
			}
		}
	}
	[RelayCommand]
	private void WinSmall() {
		var window = ClientLib.GetActiveView(this);
		if (window != null && window.WindowState == WindowState.Normal) {
			if (window.Width <= smallRect.Width) {
				(window.Left, window.Top, window.Width, window.Height) =
					(startRect.X, startRect.Y, startRect.Width, startRect.Height);
			}
			else {
				string fitPosition = AppGlobal.FitPosition;

				window.Left = fitPosition.Contains("Right")
					? SystemParameters.WorkArea.Width - smallRect.Width
					: fitPosition.Contains("Left") ? 0 : smallRect.X;

				window.Top = fitPosition.Contains("Bottom")
					? SystemParameters.WorkArea.Height - smallRect.Height
					: fitPosition.Contains("Top") ? 0 : smallRect.Y;

				window.Width = smallRect.Width;
				window.Height = smallRect.Height;
			}
		}
	}

	[RelayCommand]
	private void SelectMenu(object? parameter) {
		if (parameter is MenuData menu) {
			SelectedMenu = menu;
		}

	}
	[RelayCommand(CanExecute = nameof(CanOpenSelectedMenu))]
	async private Task DoMenu() {
		if (SelectedMenu?.ViewType == null) return;
		if (!SelectedMenu.ViewType.IsSubclassOf(typeof(Window)))
			return;
		// 権限変更前の表示などで不可のメニューへ到達した場合も開かない
		if (!_menuPermission.CanOpen(SelectedMenu.FunctionId)) {
			MessageEx.ShowWarningDialog("このメニューを使う権限がありません。管理者に確認してください。", owner: ClientLib.GetActiveView(this));
			return;
		}
		if (_menuPermission.DefaultMode == EnumPermissionDefaultMode.Warn && _menuPermission.IsByDefault(SelectedMenu.FunctionId)) {
			_logger.LogWarning("権限明細の無いメニューを既定ポリシー(警告付き許可)で起動 Profile={Profile} FunctionId={FunctionId}",
				_menuPermission.ProfileId, SelectedMenu.FunctionId);
		}
		// ログインが必要なサーバで未ログイン・期限切れなら、サーバ呼出しで401になる前に止める
		if (!await EnsureLoginForMenuAsync()) {
			return;
		}
		if (SelectedMenu.IsDialog)
			ClientLib.ExitAllWithoutMe(this);

		if (SelectedMenu.ViewType == typeof(Views._00System.SysGeneralMenteView)) {
			var selectTableView = new Views.Sub.SelectServerTableView {
				Title = "テーブル選択"
			};
			if (ClientLib.ShowDialogView(selectTableView, null, IsDialog: true) != true) {
				return;
			}

			if (selectTableView.DataContext is not Sub.SelectServerTableViewModel selectVm
					|| string.IsNullOrWhiteSpace(selectVm.SelectedTableName)) {
				MessageEx.ShowWarningDialog("テーブルが選択されていません。", owner: ClientLib.GetActiveView(this));
				return;
			}

			if (Activator.CreateInstance(SelectedMenu.ViewType) is not Window targetView) {
				return;
			}

			targetView.Title = SelectedMenu.Header;
			if (targetView.DataContext is Helpers.BaseViewModel targetVm) {
				targetVm.InitParam = SelectedMenu.InitParam;
				targetVm.AddInfo = $"{selectVm.SelectedTableName}|{selectVm.SelectedRowCount}";
			}
			// 操作履歴: 汎用テーブルメンテは選んだテーブルを起動条件に残す
			OperationLogClient.Track(targetView, SelectedMenu.FunctionId, BuildMenuPath(SelectedMenu),
				CvAsset.Common.SerializeObject(new { table = selectVm.SelectedTableName }));

			var targetRet = ClientLib.ShowDialogView(targetView, null, IsDialog: SelectedMenu.IsDialog);
			if (targetRet == true) {
				if (targetView.DataContext is _00System.LoginViewModel vm) {
					ExpireDate = vm.LoginData?.Expire.ToDtStrDateTime2();
					await afterLogin(vm);
				}
				else if (targetView.DataContext is _00System.SysSetConfigViewModel) {
					SetSubMessage();
					await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
				}
			}
			return;
		}

		if (Activator.CreateInstance(SelectedMenu.ViewType) is not Window view) return;
		view.Title = SelectedMenu.Header;
		if (view.DataContext is Helpers.BaseViewModel vm0) {
			vm0.InitParam = SelectedMenu.InitParam;
			vm0.AddInfo = SelectedMenu.AddInfo;
		}
		// 操作履歴: AddInfo は説明文のことが多いので残さず、起動パラメータ(InitParam)だけを残す
		OperationLogClient.Track(view, SelectedMenu.FunctionId, BuildMenuPath(SelectedMenu),
			SelectedMenu.InitParam != 0 ? CvAsset.Common.SerializeObject(new { initParam = SelectedMenu.InitParam }) : string.Empty);
		var ret = ClientLib.ShowDialogView(view, null, IsDialog: SelectedMenu.IsDialog);
		if (ret == true) {
			if (view.DataContext is _00System.LoginViewModel vm) {
				ExpireDate = vm.LoginData?.Expire.ToDtStrDateTime2();
				await afterLogin(vm);
			}
			else if (view.DataContext is _00System.SysSetConfigViewModel) {
				SetSubMessage();
				await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
			}
		}
	}
	/// <summary>
	/// メニュー起動前のログイン確認。認証を解除したUAT用サーバではログイン無しで通す。
	/// </summary>
	/// <returns>起動してよければ true</returns>
	async Task<bool> EnsureLoginForMenuAsync() {
		var state = AppGlobal.GetLoginState();
		if (state == EnumClientLoginState.LoggedIn) {
			return true;
		}
		if (!await AppGlobal.GetServerAuthRequiredAsync(App.GetHostLifetimeToken())) {
			return true;
		}
		var message = state == EnumClientLoginState.Expired
			? "ログイン期限が切れています。再度ログインしてください。"
			: "ログインしていません。ログインしてから実行してください。";
		MessageEx.ShowWarningDialog(message, owner: ClientLib.GetActiveView(this));
		return false;
	}
	async Task afterLogin(_00System.LoginViewModel vm) {
		if (vm?.LoginData != null) {
			await LoadSysmanForLoginAsync();
			// 権限プロファイル・お気に入りに応じて、ログイン結果でメニューを作り直す
			await UpdateMenuForLoginAsync(vm);
			ExpireDate = vm.LoginData?.Expire.ToDtStrDateTime2();
			InfolocalUser.LoginTime = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
			InfolocalUser.ExpireTime = ExpireDate;
			var serverVer = Common.DeserializeObject<InfoServer>(vm.LoginData?.InfoPayload ?? "");
			if (serverVer != null && !string.IsNullOrEmpty(serverVer.Product)) {
				InfolocalServer = serverVer;
				InfolocalServer.Url = AppGlobal.Url;
			}
			await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
		}
		SetSubMessage();
	}

	/// <summary>
	/// 管理マスタ（税率・端数処理など）をローカルメモリへ読み込む。失敗しても、使うときに取得し直すのでログインは続ける。
	/// </summary>
	private async Task LoadSysmanForLoginAsync() {
		try {
			await AppGlobal.LogicReloadSysman();
		}
		catch (Exception ex) {
			_logger.LogWarning(ex, "ログイン時の管理マスタの取得に失敗");
		}
	}

	/// <summary>
	/// ログインユーザの権限プロファイルとお気に入りを読み込み、メニューを作り直す（Doc/spec/2026-10-20_メニュー実行権限と個人メニュー_最小変更設計案.md §4）。
	/// 選択中メニューは作り直しで無効になるためクリアする。
	/// </summary>
	private async Task UpdateMenuForLoginAsync(_00System.LoginViewModel vm) {
		AppGlobal.CurrentRole = AppGlobal.ToLoginRole(vm.LoginData!.Role);
		try {
			_menuPermission = await MenuPermission.LoadAsync(vm.LoginData.PermissionProfileId, App.GetHostLifetimeToken());
		}
		catch (Exception ex) {
			// 業務メニュー権限はセキュリティ境界ではないので、読めなければ従来どおり全メニューで続ける
			_logger.LogWarning(ex, "権限情報の取得に失敗 Profile={Profile}", vm.LoginData.PermissionProfileId);
			_menuPermission = MenuPermission.AllowAll;
			MessageEx.ShowWarningDialog("権限情報を取得できませんでした。すべてのメニューを表示します。", ex.Message, ClientLib.GetActiveView(this));
		}
		// トークン更新(InitParam=1)の画面は設定ファイルのログインIDを表示するだけなので、
		// ログイン済みならログインしたときのIDを引き継ぐ（別IDでログインした端末で他人のお気に入りを開かないため）
		var loginId = vm.InitParam == 1 && _favoriteLoginId != null ? _favoriteLoginId
			: string.IsNullOrWhiteSpace(vm.LoginId) ? AppGlobal.Application.LoginId : vm.LoginId;
		_favoriteLoginId = string.IsNullOrWhiteSpace(loginId) ? null : loginId;
		_favorites = [];
		_favoritesBroken = false;
		if (_favoriteLoginId != null) {
			try {
				_favorites = MenuFavoriteStore.Load(_favoriteLoginId);
			}
			catch (Exception ex) {
				_favoritesBroken = true;
				_logger.LogWarning(ex, "お気に入りの読込に失敗 Path={Path}", MenuFavoriteStore.GetFilePath(_favoriteLoginId));
				MessageEx.ShowWarningDialog("お気に入りを読み込めませんでした。お気に入りは表示されず、追加・解除もできません。",
					$"{MenuFavoriteStore.GetFilePath(_favoriteLoginId)}\n{ex.Message}", ClientLib.GetActiveView(this));
			}
		}
		SelectedMenu = null;
		MenuItems = MenuData.CreateFor(MenuData.CreateDefault(), _menuPermission.CanOpen, _favorites);
		IsMenuReady = true;
	}

	bool CanAddFavorite() => !_favoritesBroken && _favoriteLoginId != null
		&& SelectedMenu is { IsExecutable: true, IsFavoriteEntry: false } menu && !_favorites.Contains(menu.FunctionId ?? string.Empty);

	/// <summary>選択中のメニューをお気に入りの末尾へ追加する</summary>
	[RelayCommand(CanExecute = nameof(CanAddFavorite))]
	private void AddFavorite() {
		if (SelectedMenu?.FunctionId is not string functionId) return;
		SaveFavorites([.. _favorites, functionId]);
	}

	bool CanRemoveFavorite() => !_favoritesBroken && _favoriteLoginId != null && SelectedMenu?.IsFavoriteEntry == true;

	/// <summary>選択中のお気に入り項目を外す</summary>
	[RelayCommand(CanExecute = nameof(CanRemoveFavorite))]
	private void RemoveFavorite() {
		if (SelectedMenu?.FunctionId is not string functionId) return;
		SelectedMenu = null;
		SaveFavorites([.. _favorites.Where(x => x != functionId)]);
	}

	private void SaveFavorites(List<string> favorites) {
		try {
			MenuFavoriteStore.Save(_favoriteLoginId!, favorites);
			_favorites = favorites;
		}
		catch (Exception ex) {
			_logger.LogWarning(ex, "お気に入りの保存に失敗");
			MessageEx.ShowErrorDialog($"お気に入りを保存できませんでした。{ex.Message}", owner: ClientLib.GetActiveView(this));
			return;
		}
		MenuData.ReplaceFavoriteFolder(MenuItems, _favorites);
		AddFavoriteCommand.NotifyCanExecuteChanged();
		RemoveFavoriteCommand.NotifyCanExecuteChanged();
	}

	/// <summary>ショートカットでログイン画面を呼び出す</summary>
	[RelayCommand]
	async private Task ShowLogin() {
		ClientLib.ExitAllWithoutMe(this);
		var view = new Views._00System.LoginView { Title = "ログイン" };
		if (ClientLib.ShowDialogView(view, this, IsDialog: true) == true
			&& view.DataContext is _00System.LoginViewModel vm)
			await afterLogin(vm);
	}
	/// <summary>ショートカットでリフレッシュ画面を呼び出す</summary>
	[RelayCommand]
	async private Task ShowRefresh() {
		ClientLib.ExitAllWithoutMe(this);
		var view = new Views._00System.LoginView { Title = "ログイントークンリフレッシュ" };
		if (view.DataContext is _00System.LoginViewModel vm) {
			vm.InitParam = 1;
			if (ClientLib.ShowDialogView(view, this, IsDialog: true) == true)
				await afterLogin(vm);
		}
	}
	[RelayCommand]
	async private Task ShowSetting() {
		ClientLib.ExitAllWithoutMe(this);
		var view = new Views._00System.SysSetConfigView { Title = "環境設定" };
		if (view.DataContext is _00System.SysSetConfigViewModel vm) {
			if (ClientLib.ShowDialogView(view, this, IsDialog: true) == true) {
				SetSubMessage();
				await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
			}
		}
	}
	[RelayCommand]
	private void ShowUpgrade() {
		ClientLib.ExitAllWithoutMe(this);
		var view = new Views._00System.SysUpgradeView { Title = "システムアップデート" };
		ClientLib.ShowDialogView(view, this, IsDialog: true);
	}

	[RelayCommand]
	private void ToggleTheme() {
		App.ThemeService.ToggleTheme();
		//App.SaveThemePreference(App.ThemeService.CurrentTheme);
	}

	[RelayCommand]
	private void ToggleMainTheme() {
		App.MainThemeService.ToggleMainTheme();
		//App.SaveMainThemePreference(App.MainThemeService.CurrentTheme);
	}

	[ObservableProperty]
	public partial string MainThemeButtonLabel { get; set; } = "テーマ切替(Default)";

	private void UpdateMainThemeButtonLabel(MainTheme theme) {
		MainThemeButtonLabel = $"テーマ切替({theme})";
	}

	// ── 天気ダッシュボード ──────────────────────

	[ObservableProperty]
	public partial WeatherInfo? CurrentWeather { get; set; }

	[ObservableProperty]
	public partial string WeatherIconKind { get; set; } = "WeatherSunny";

	[ObservableProperty]
	public partial string WeatherTemperature { get; set; } = "--℃";

	[ObservableProperty]
	public partial string WeatherDescription { get; set; } = "取得中...";

	[ObservableProperty]
	public partial string WeatherLocation { get; set; } = "";

	[ObservableProperty]
	public partial string Sunrise { get; set; } = "";
	[ObservableProperty]
	public partial string Sunset { get; set; } = "";

	[ObservableProperty]
	public partial string Humidity { get; set; } = "";
	[ObservableProperty]
	public partial string WindSpeed { get; set; } = "";

	[ObservableProperty]
	public partial string JmaWeatherOverviewToolTip { get; set; } = "気象庁概要予報を取得中...";

	public string JmaWeatherOverviewSourceUrl => BuildJmaWeatherOverviewSourceUrl(AppGlobal.JmaWeatherAreaCode);


	[ObservableProperty]
	public partial ForecastChartData? ForecastChart { get; set; }

	private DispatcherTimer? _weatherTimer;

	private async void StartWeatherAndCalendar() {
		await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
		if (_disposed) {
			return;
		}

		// 天気は30分おきに更新
		_weatherTimer = new DispatcherTimer {
			Interval = TimeSpan.FromMinutes(30)
		};
		_weatherTimer.Tick += async (s, e) => await RefreshWeatherDashboardAsync(App.GetHostLifetimeToken());
		_weatherTimer.Start();
	}

	private async Task RefreshWeatherDashboardAsync(CancellationToken cancellationToken) {
		await Task.WhenAll(
			RefreshWeatherServerAsync(cancellationToken),
			RefreshJmaWeatherOverviewAsync(cancellationToken));
	}

	private async Task RefreshWeatherServerAsync(CancellationToken cancellationToken) {
		try {
			cancellationToken.ThrowIfCancellationRequested();
			// 天気・気温はサーバのWeatherService経由で、ログインが必要なサーバでは未ログイン・期限切れだと401になる。
			// その場合は取得せず、ログイン後(afterLogin)の再取得に任せる。期限切れは直前の表示を残す。
			var loginState = AppGlobal.GetLoginState();
			if (loginState != EnumClientLoginState.LoggedIn
				&& await AppGlobal.GetServerAuthRequiredAsync(cancellationToken)) {
				if (loginState == EnumClientLoginState.NotLoggedIn) {
					WeatherDescription = "ログイン後に表示します";
				}
				return;
			}
			var weatherService = AppGlobal.GetGrpcService<IWeatherService>();
			var reagion = AppGlobal.WeatherRegion;
			var weather = await weatherService.GetCurrentWeatherAsync(reagion, AppGlobal.GetDefaultCallContext(cancellationToken, WeatherGrpcTimeout));
			cancellationToken.ThrowIfCancellationRequested();
			if (weather != null) {
				CurrentWeather = weather;
				WeatherIconKind = weather.IconKind;
				WeatherTemperature = $"{weather.Temperature:F0}℃";
				WeatherDescription = weather.Description;
				WeatherLocation = weather.Location;
				Sunrise = $"日の出 {weather.Sunrise:HH:mm}";
				Sunset = $"日の入 {weather.Sunset:HH:mm}";
				Humidity = $"湿度 {weather.Humidity}%";
				WindSpeed = $"風速 {weather.WindSpeed}m/s";
			}
			var forecasts = await weatherService.GetHourlyForecastAsync(reagion, AppGlobal.GetDefaultCallContext(cancellationToken, WeatherGrpcTimeout));
			cancellationToken.ThrowIfCancellationRequested();
			if (forecasts.Count > 0) {
				_hourlyForecasts = forecasts;
				UpdateForecastChart();
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			return;
		}
		catch {
			WeatherDescription = "天気情報を取得できませんでした";
		}
	}

	private async Task RefreshJmaWeatherOverviewAsync(CancellationToken cancellationToken) {
		try {
			cancellationToken.ThrowIfCancellationRequested();
			var areaCode = NormalizeJmaWeatherAreaCode(AppGlobal.JmaWeatherAreaCode);
			OnPropertyChanged(nameof(JmaWeatherOverviewSourceUrl));
			using var client = new HttpClient { Timeout = JmaWeatherTimeout };
			using var response = await client.GetAsync($"{JmaWeatherOverviewBaseUrl}{areaCode}.json", cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			if (!response.IsSuccessStatusCode) {
				JmaWeatherOverviewToolTip = $"気象庁概要予報を取得できませんでした ({areaCode})";
				return;
			}

			await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			var overview = await JsonSerializer.DeserializeAsync<JmaOverviewForecast>(stream, cancellationToken: cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			JmaWeatherOverviewToolTip = overview == null
				? $"気象庁概要予報を取得できませんでした ({areaCode})"
				: FormatJmaWeatherOverview(overview, areaCode);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			return;
		}
		catch {
			JmaWeatherOverviewToolTip = "気象庁概要予報を取得できませんでした";
		}
	}

	[RelayCommand]
	private void OpenJmaWeatherOverviewSource() =>
		ClientLib.OpenUrl(BuildJmaWeatherOverviewSourceUrl(AppGlobal.JmaWeatherAreaCode));

	private static string BuildJmaWeatherOverviewSourceUrl(string? areaCode) {
		return $"{JmaWeatherForecastPageBaseUrl}{NormalizeJmaWeatherAreaCode(areaCode)}";
	}

	private static string NormalizeJmaWeatherAreaCode(string? areaCode) {
		var normalized = string.IsNullOrWhiteSpace(areaCode) ? DefaultJmaWeatherAreaCode : areaCode.Trim();
		return normalized.Length == 6 && normalized.All(char.IsDigit)
			? normalized
			: DefaultJmaWeatherAreaCode;
	}

	private static string FormatJmaWeatherOverview(JmaOverviewForecast overview, string areaCode) {
		var lines = new List<string> {
			$"{(string.IsNullOrWhiteSpace(overview.PublishingOffice) ? "気象庁" : overview.PublishingOffice)} {FormatJmaReportDateTime(overview.ReportDatetime)}",
			string.IsNullOrWhiteSpace(overview.TargetArea) ? $"予報区 {areaCode}" : $"{overview.TargetArea} ({areaCode})",
		};

		var headline = NormalizeJmaText(overview.HeadlineText);
		if (!string.IsNullOrWhiteSpace(headline)) {
			lines.Add(string.Empty);
			lines.Add(headline);
		}

		var text = NormalizeJmaText(overview.Text);
		if (!string.IsNullOrWhiteSpace(text)) {
			lines.Add(string.Empty);
			lines.Add(text);
		}

		return string.Join(Environment.NewLine, lines);
	}

	private static string FormatJmaReportDateTime(string? reportDatetime) {
		if (DateTimeOffset.TryParse(reportDatetime, out var parsed)) {
			return $"{parsed.ToOffset(TimeSpan.FromHours(9)):yyyy/MM/dd HH:mm} 発表";
		}

		return "発表時刻不明";
	}

	private static string NormalizeJmaText(string? text) {
		return string.IsNullOrWhiteSpace(text)
			? string.Empty
			: text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
	}

	private async void StartClock() {
		// 1. 初回実行
		UpdateDateTime();
		// 2. 「次の秒」までのミリ秒を計算する  例: 現在 12:00:00.350 なら、残り 650ms 待機する
		int delayUntilNextSecond = 1000 - DateTime.Now.Millisecond;

		// 3. 次の秒の切り替わりまで非同期で待機
		await Task.Delay(delayUntilNextSecond);
		if (_disposed) {
			return;
		}
		_timer = new DispatcherTimer {
			Interval = TimeSpan.FromSeconds(1)
		};
		_timer.Tick += (s, e) => UpdateDateTime();
		_timer.Start();
	}

	private async Task LoadHolidaysAsync() {
		try {
			using var client = new HttpClient();
			using var response = await client.GetAsync("https://holidays-jp.github.io/api/v1/date.json");
			if (!response.IsSuccessStatusCode) {
				_holidays = null;
				return;
			}
			var json = await response.Content.ReadAsStringAsync();
			if (string.IsNullOrWhiteSpace(json)) {
				_holidays = null;
				return;
			}
			_holidays = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
			Application.Current?.Dispatcher.Invoke(UpdateDateTime);
		}
		catch {
			_holidays = null;
		}
	}

	private void UpdateDateTime() {
		var now = DateTime.Now;
		if (now.Date != checkDate) {
			culture.DateTimeFormat.Calendar = new System.Globalization.JapaneseCalendar();
			CurrentDate = $"{now:yy/MM/dd} {now.ToString("gy", culture)}";
			UpdateKyureki(now);
			checkDate = now.Date;
		}
		CurrentTime = now.ToString("ddd HH:mm:ss");
		CurrentTimeDay = $"{now:ddd} ";
		CurrentTimeClock = now.ToString("HH:mm:ss");

		var dateKey = now.ToString("yyyy-MM-dd");
		if (_holidays?.TryGetValue(dateKey, out var holiday) == true) {
			CurrentTimeDayForeground = Brushes.Red;
			HolidayName = $" {holiday}";
		}
		else {
			HolidayName = "";
			CurrentTimeDayForeground = now.DayOfWeek switch {
				DayOfWeek.Saturday => Brushes.LightBlue,
				DayOfWeek.Sunday => Brushes.Red,
				_ => FindResource("TitleColor") as SolidColorBrush ?? Brushes.White
			};
		}
	}

	private static System.Globalization.JapaneseLunisolarCalendar luna = new System.Globalization.JapaneseLunisolarCalendar();
	private void UpdateKyureki(DateTime now) {
		Kyureki = $"旧: {now.ToSimpleLunisolarStr()}";
		// 月相の計算・描画は MoonPhaseIcon が行う。
		MoonDate = now.Date;
		MoonPhaseNote = $"旧暦 {now.ToSimpleLunisolarStrDigit()}";
		SolarTerm = GetSolarTermName(now);
	}

	private static string GetSolarTermName(DateTime date) {
		var japanSolarTerms = new Dictionary<string, string>
		{ { "芒种", "芒種" },{ "处暑", "処暑" }, { "惊蛰", "啓蟄" }, { "谷雨", "穀雨" }, { "小满", "小満" } };

		try {
			var solarDay = TymeSolarDay.FromYmd(date.Year, date.Month, date.Day);
			var term = solarDay.Term;
			var chinaTerm = term?.GetName() ?? "";
			var japanTerm = japanSolarTerms.TryGetValue(chinaTerm, out var jp) ? jp : chinaTerm;
			return japanTerm;
		}
		catch {
			return "";
		}
	}

	private void UpdateForecastChart() {
		if (_hourlyForecasts.Count == 0) {
			ForecastChart = null;
			return;
		}

		var minTemperature = Math.Floor(_hourlyForecasts.Min(forecast => forecast.Temperature) / 5) * 5;
		var maxTemperature = Math.Ceiling(_hourlyForecasts.Max(forecast => forecast.Temperature) / 5) * 5;
		ForecastChart = new ForecastChartData(
			_hourlyForecasts.Select(forecast => new ForecastChartPoint(forecast.DateTime, forecast.TimeLabel, forecast.Temperature, forecast.PrecipitationMm)).ToArray(),
			minTemperature,
			maxTemperature);
	}

	private static object? FindResource(string key) {
		var resources = Application.Current?.Resources;
		if (resources == null) {
			return null;
		}

		if (resources.Contains(key)) {
			return resources[key];
		}

		for (int i = resources.MergedDictionaries.Count - 1; i >= 0; i--) {
			var dictionary = resources.MergedDictionaries[i];
			if (dictionary.Contains(key)) {
				return dictionary[key];
			}
		}

		return null;
	}

	/// <summary>
	/// 指定したMenuDataの親のHeaderを再帰的に探索して返す
	/// </summary>
	/// <summary>
	/// 操作履歴用のメニュー階層表示（例「■ 売上 › ▲ 店舗業務 › 店舗売上入力」）。見つからなければ見出しだけ。
	/// </summary>
	private string BuildMenuPath(MenuData target) {
		var path = new List<string>();
		return FindMenuPath(MenuItems, target, path) ? string.Join(" › ", path) : target.Header;
	}

	private static bool FindMenuPath(IEnumerable<MenuData> nodes, MenuData target, List<string> path) {
		foreach (var node in nodes) {
			path.Add(node.Header);
			if (ReferenceEquals(node, target) || (node.SubItems != null && FindMenuPath(node.SubItems, target, path))) {
				return true;
			}
			path.RemoveAt(path.Count - 1);
		}
		return false;
	}

	private string? FindParentHeader(IEnumerable<MenuData> nodes, MenuData? target) {
		if (target == null) return null;
		foreach (var node in nodes) {
			if (node.SubItems != null && node.SubItems.Contains(target))
				return node.Header;
			if (node.SubItems != null) {
				var found = FindParentHeader(node.SubItems, target);
				if (found != null) return found;
			}
		}
		return null;
	}

	private sealed class JmaOverviewForecast {
		[JsonPropertyName("publishingOffice")]
		public string? PublishingOffice { get; set; }

		[JsonPropertyName("reportDatetime")]
		public string? ReportDatetime { get; set; }

		[JsonPropertyName("targetArea")]
		public string? TargetArea { get; set; }

		[JsonPropertyName("headlineText")]
		public string? HeadlineText { get; set; }

		[JsonPropertyName("text")]
		public string? Text { get; set; }
	}
}

public sealed record ForecastChartData(
	IReadOnlyList<ForecastChartPoint> Points,
	double MinTemperature,
	double MaxTemperature);

public sealed record ForecastChartPoint(
	DateTime DateTime,
	string TimeLabel,
	double Temperature,
	double PrecipitationMm);
