param(
    # 読み書きする versions ファイルのパス。省略時はリポジトリ直下の versions。
    [string]$VersionsPath = (Join-Path $PSScriptRoot '..\versions'),

    # 指定時は major.minor.patch の patch だけを +1 して保存する。
    [switch]$Increment
)

# 製品版数はリポジトリ直下の versions（1行 X.Y.Z）だけで管理する。
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

if (-not [System.IO.File]::Exists($VersionsPath)) {
    exit 1
}

$version = [System.IO.File]::ReadAllText($VersionsPath, $utf8NoBom).Trim()

# x.y.z 形式以外は不正な配布バージョンとして停止する。
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    exit 1
}

if ($Increment) {
    # publish 時の自動採番は patch だけを +1 し、major / minor は変更しない。
    $versionParts = $version.Split('.')
    $version = '{0}.{1}.{2}' -f $versionParts[0], $versionParts[1], ([int]$versionParts[2] + 1)
    [System.IO.File]::WriteAllText($VersionsPath, $version + "`r`n", $utf8NoBom)
}

# bat の for /f で受け取れるよう、最終的な版数だけを標準出力する。
$version
