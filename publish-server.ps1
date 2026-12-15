param(
    # 省略時はリポジトリ直下の versions。指定時は versions と一致する必要がある。
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$utf8 = [System.Text.UTF8Encoding]::new($false)
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$root = $PSScriptRoot
# 製品版数は versions だけで管理し、ビルド時に exe へ書き込まれる。発行物にも versions を外置きで同梱する。
$sourceVersion = [IO.File]::ReadAllText((Join-Path $root 'versions')).Trim()
if ($sourceVersion -notmatch '^\d+\.\d+\.\d+$') { Write-Error 'Invalid versions file.'; exit 1 }
if (-not $Version) { $Version = $sourceVersion }
if ($Version -ne $sourceVersion) { Write-Error "Release version $Version does not match versions $sourceVersion."; exit 1 }
$releaseDir = Join-Path $root "Releases\$Version"
$workDir = Join-Path $root ('CvServer\bin\publish-server\' + [guid]::NewGuid().ToString('N'))
$runtimes = @('win-x64', 'linux-x64')
$printProject = Join-Path $root 'CvPrints\CvPrints.csproj'
$originalPrintProject = $null

try {
    # 既存の配布ZIPを上書きしない。ビルド出力は毎回新しい作業フォルダへ作る。
    foreach ($rid in $runtimes) {
        if (Test-Path -LiteralPath (Join-Path $releaseDir "CvServer-$Version-$rid.zip")) {
            throw "Release archive already exists: CvServer-$Version-$rid.zip"
        }
    }
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    # 印刷設定は発行中だけfalseにし、元のバイト列をfinallyで復元する。
    $originalPrintProject = [IO.File]::ReadAllBytes($printProject)
    $printContent = [IO.File]::ReadAllText($printProject)
    if ([regex]::Matches($printContent, '<PrintEnable>[^<]*</PrintEnable>').Count -ne 1) {
        throw 'Expected exactly one PrintEnable property in CvPrints.csproj.'
    }
    [IO.File]::WriteAllText($printProject, [regex]::Replace($printContent, '<PrintEnable>[^<]*</PrintEnable>', '<PrintEnable>false</PrintEnable>'), $utf8)
    Push-Location $root
    try {
        foreach ($rid in $runtimes) {
            $publishDir = Join-Path $workDir $rid
            # FileVersion / InformationalVersion は CvVersion.props が versions から設定し、AssemblyVersionは維持する。
            # 反射・JSONを保つためtrimは無効。ランタイム・ネイティブDLLも単一実行ファイルへ含める。
            & dotnet publish (Join-Path $root 'CvServer\CvServer.csproj') -c Release -r $rid --self-contained true -o $publishDir -p:PublishTrimmed=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -p:PrintEnable=false
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $rid" }
            # サーバは実行時に exe と同じ場所の versions を読む。Windows は exe の FileVersion も照合する。
            $versionsFile = Join-Path $publishDir 'versions'
            if (-not (Test-Path -LiteralPath $versionsFile) -or ([IO.File]::ReadAllText($versionsFile).Trim() -ne $Version)) { throw "versions mismatch in publish output: $rid" }
            if ($rid -like 'win-*') {
                $info = (Get-Item -LiteralPath (Join-Path $publishDir 'CvServer.exe')).VersionInfo
                $exeVersion = '{0}.{1}.{2}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
                if ($exeVersion -ne $Version) { throw "CvServer.exe FileVersion mismatch: $exeVersion" }
            }

            # ローカルの認証情報を配布しない。設定は公開用雛形のみを同梱する。
            Get-ChildItem -LiteralPath $publishDir -Filter 'appsettings*.json' | Remove-Item -Force
            $settings = @{
                Database = @{ Provider = 'Sqlite' }
                ConnectionStrings = @{ sqlite = 'server.db' }
                WebAuthJwt = @{
                    SecretKey = ''
                    Issuer = 'CreativeVision10'
                    Audience = 'CreativeVision10'
                    Lifetime = '60'
                    Refreshtime = '1440'
                }
                Kestrel = @{
                    EndpointDefaults = @{ Protocols = 'Http2' }
                    Endpoints = @{ Http = @{ Url = 'http://localhost:5002' } }
                }
                PrintServer = @{
                    UsePrint = $false
                    PrintBaseDir = '.'
                    PrintFormDir = 'printform'
                    PrintOutputDir = 'wrk'
                }
                Diagnostics = @{ EnableDetailedRequestLogging = $false }
                NLog = @{
                    targets = @{ console = @{ type = 'Console' } }
                    rules = @(@{ logger = '*'; minLevel = 'Info'; writeTo = 'console' })
                }
            }
            [IO.File]::WriteAllText((Join-Path $publishDir 'appsettings.json'), (($settings | ConvertTo-Json -Depth 8) -replace '\r?\n', "`r`n") + "`r`n", $utf8)
            Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $publishDir
            # DB、証明書、秘密鍵が意図せず出力された場合は公開ZIPを作らず停止する。
            $privateFiles = @(Get-ChildItem -LiteralPath $publishDir -File -Recurse | Where-Object { $_.Extension -in @('.db', '.sqlite', '.sqlite3', '.pfx', '.p12', '.pem', '.key') })
            if ($privateFiles.Count -gt 0) { throw 'Private data found in publish output. Review the staging directory.' }
            $archive = Join-Path $releaseDir "CvServer-$Version-$rid.zip"
            Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $archive -CompressionLevel Optimal
            Write-Host "[INFO] Created: $archive"
        }
    }
    finally { Pop-Location }
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
finally {
    if ($null -ne $originalPrintProject) {
        [IO.File]::WriteAllBytes($printProject, $originalPrintProject)
    }
}
