param(
    # 省略時はリポジトリ直下の versions の版数。
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)
$ErrorActionPreference = 'Stop'
try {
    if (-not $Version) { $Version = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'versions')).Trim() }
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid versions file.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $releaseDir = Join-Path $PSScriptRoot "Releases\$Version"
    $names = @("CvServer-$Version-win-x64.zip", "CvServer-$Version-linux-x64.zip", "CreativeVision10-$Version-win-x64-Portable.zip")
    $urls = @()
    foreach ($name in $names) {
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $releaseDir $name))
        try {
            $private = @($zip.Entries | Where-Object {
                $_.FullName -match '(?i)printstream|ikvm|\.(db|sqlite|sqlite3|pfx|p12|pem|key)$'
            })
            if ($private.Count -gt 0) { throw "Private data or printing dependency found: $name" }
            $configs = @($zip.Entries | Where-Object { $_.FullName -match '(^|/)appsettings[^/]*\.json$' })
            if ($configs.Count -ne 1 -or $configs[0].Name -ne 'appsettings.json') { throw "Unexpected settings files: $name" }
            $reader = [IO.StreamReader]::new($configs[0].Open())
            try { $content = $reader.ReadToEnd() }
            finally { $reader.Dispose() }
            foreach ($match in [regex]::Matches($content, '"([^"\r\n]*(?:Password|Pass|Secret|ApiKey|ClientId|LoginId|Token|UserId)[^"\r\n]*)"\s*:\s*"([^"]*)"', [Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
                if ($match.Groups[2].Value -ne '') { throw "Credential-like value found: $name" }
            }
            if ($name.StartsWith('CvServer-')) {
                # サーバの版数は同梱の versions で照合する（Linux の実行ファイルには版数リソースがない）。
                $versionsEntry = $zip.GetEntry('versions')
                if ($null -eq $versionsEntry) { throw "Server versions missing: $name" }
                $versionReader = [IO.StreamReader]::new($versionsEntry.Open())
                try { $serverVersion = $versionReader.ReadToEnd().Trim() }
                finally { $versionReader.Dispose() }
                if ($serverVersion -ne $Version) { throw "Server version mismatch: $name" }
                $settings = $content | ConvertFrom-Json
                if ($settings.WebAuthJwt.SecretKey -ne '' -or $settings.ConnectionStrings.sqlite -ne 'server.db') { throw "Server settings mismatch: $name" }
                $urls += [string]$settings.Kestrel.Endpoints.Http.Url
            }
            else {
                # クライアントの版数は exe の FileVersion で照合する（設定には版数を持たない）。
                $exeEntry = $zip.GetEntry('current/CreativeVision10.exe')
                if ($null -eq $exeEntry) { throw 'Client executable missing.' }
                $tempExe = Join-Path ([IO.Path]::GetTempPath()) ('cv10-client-' + [guid]::NewGuid().ToString('N') + '.exe')
                try {
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($exeEntry, $tempExe)
                    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($tempExe)
                    $actualVersion = '{0}.{1}.{2}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
                }
                finally { Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue }
                if ($actualVersion -ne $Version) { throw "Client version mismatch: $actualVersion" }
                $urls += [regex]::Match($content, '"ConnectionStrings"\s*:\s*\{[^}]*?"Url"\s*:\s*"([^"]*)"').Groups[1].Value
                if ($content -match '"FeedUrl"\s*:\s*"[^"]+"') { throw 'Update feed must be unset.' }
            }
            if ($content -match '(?i)(password|pwd|user id)\s*=') { throw "Credential-like connection string found: $name" }
            if ($null -eq $zip.GetEntry('LICENSE') -and $null -eq $zip.GetEntry('current/LICENSE')) { throw "License missing: $name" }
            Write-Host "[INFO] Verified: $name"
        }
        finally { $zip.Dispose() }
    }
    if (-not $urls[0] -or $urls[0] -ne $urls[1] -or $urls[0] -ne $urls[2]) { throw 'Server/client endpoints do not match.' }
    $lines = foreach ($name in $names) {
        '{0}  {1}' -f (Get-FileHash -LiteralPath (Join-Path $releaseDir $name) -Algorithm SHA256).Hash.ToLowerInvariant(), $name
    }
    $utf8 = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllLines((Join-Path $releaseDir 'SHA256SUMS.txt'), [string[]]$lines, $utf8)
    $notes = Join-Path $PSScriptRoot "Doc\spec\リリースノート_$Version.md"
    if (Test-Path -LiteralPath $notes) { Copy-Item -LiteralPath $notes -Destination (Join-Path $releaseDir 'release-notes.md') }
    Write-Host "[INFO] Verified endpoint: $($urls[0])"
    Write-Host "[INFO] Created SHA256SUMS.txt"
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
