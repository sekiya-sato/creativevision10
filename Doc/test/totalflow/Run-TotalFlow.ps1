# 総合テスト(totalflow)の環境を作って実行する。
# リポジトリと開発DBは変更しない。認証解除・ビルド・試験用DBはすべて -Work の下で行う。
#   .\Doc\test\totalflow\Run-TotalFlow.ps1            通常
#   .\Doc\test\totalflow\Run-TotalFlow.ps1 -Strict    判断待ち(仕様書§7)の差も失敗にする
#   .\Doc\test\totalflow\Run-TotalFlow.ps1 -Provider MariaDb   MariaDB / PostgreSQL(-Provider Postgres)で実行する
#     接続先は CvServer\appsettings.Development.json。専用の cv_totalflow（MariaDBはDB、PostgreSQLはスキーマ）を作り直して使い、他は変更しない。
#   -SkipBuild を付けると、-Work の前回のビルドを使う（別の -Port で複数のDBを同時に実行できる）。
[CmdletBinding()]
param(
	[string]$Work = (Join-Path ([IO.Path]::GetTempPath()) 'cv10-totalflow'),
	[string]$Source = '',
	[int]$Port = 5027,
	[ValidateSet('Sqlite', 'MariaDb', 'Postgres')][string]$Provider = 'Sqlite',
	[switch]$SkipBuild,
	[switch]$Strict
)
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
if (-not $Source) { $Source = Join-Path $repo 'CvServer\server-user52.db' }
$Work = [IO.Path]::GetFullPath($Work)
if ($Work.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw '-Work はリポジトリの外を指定してください。' }
if (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue) { throw "ポート $Port は使用中です。-Port で別の番号を指定してください。" }
$iso = Join-Path $Work 'src'
$db = Join-Path $Work ('run-{0}-{1:yyyyMMdd-HHmmss}.db' -f $Provider.ToLowerInvariant(), (Get-Date))
New-Item -ItemType Directory -Force $iso | Out-Null

$env:DOTNET_ENVIRONMENT = $env:ASPNETCORE_ENVIRONMENT = 'Development'
if (-not $SkipBuild) {
	# 管理対象と未追跡のファイル＋ビルドに必要な管理外ファイルを写す（bin/obj は写さない。2回目以降は差分だけビルドする）
	$files = @(git -C $repo -c core.quotepath=off ls-files -co --exclude-standard) + 'CvPrints/printstream.jar', 'CvServer/appsettings.Development.json', 'CvWpfclient/appsettings.Development.json'
	foreach ($file in $files) {
		$from = Join-Path $repo $file
		if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { continue }
		$to = Join-Path $iso $file
		New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
		Copy-Item -LiteralPath $from -Destination $to -Force
	}
	& (Join-Path $iso 'Doc\spec\tools\change4uat_run.ps1') | Select-Object -Last 1
	foreach ($project in 'CvServer\CvServer.csproj', 'Doc\test\UatVm\UatVm.csproj') {
		& 'C:\gitroot\UT\vscmd.bat' dotnet build (Join-Path $iso $project) -v q -nologo | Select-String 'error|エラー'
		if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました: $project" }
	}
}
python (Join-Path $PSScriptRoot 'slim_db.py') $Source $db
if ($LASTEXITCODE -ne 0) { throw '試験用DBを作れませんでした。' }

$env:UATVM_TOTALFLOW_STRICT = $Strict ? '1' : '0'
$env:Database__Provider = $Provider
Push-Location (Join-Path $iso 'CvWpfclient')
try {
	& (Get-ChildItem (Join-Path $iso 'Doc\test\UatVm\bin\Debug') -Recurse -Filter UatVm.exe | Select-Object -First 1).FullName totalflow --manage-server --url "http://127.0.0.1:$Port" --sqlite $db
	$code = $LASTEXITCODE
}
finally {
	Pop-Location
	Remove-Item Env:UATVM_TOTALFLOW_STRICT, Env:Database__Provider
}
Write-Host "結果: $(Join-Path $iso 'Doc\test\UatVm\out')"
Write-Host "試験用DB: $db（不要になったら $Work ごと削除してください）"
exit $code
