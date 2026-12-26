$ErrorActionPreference = "Stop"

$Repo = if ($env:LIUNIUM_REPO) { $env:LIUNIUM_REPO } else { "MacroSTAR-Org/LiuniumAgent" }
$Version = if ($env:LIUNIUM_VERSION) { $env:LIUNIUM_VERSION } else { "latest" }
$InstallDir = if ($env:LIUNIUM_INSTALL_DIR) { $env:LIUNIUM_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA "LiuniumAgent" }

$Rid = "win-x64"
$Archive = "liunium-agent-$Rid.zip"
$BaseUrl = if ($Version -eq "latest") {
    "https://github.com/$Repo/releases/latest/download"
} else {
    "https://github.com/$Repo/releases/download/$Version"
}

$ArchiveUrl = "$BaseUrl/$Archive"
$SumsUrl = "$BaseUrl/SHA256SUMS.txt"

$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("liunium-install-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $TempDir -Force | Out-Null

try {
    Write-Host "[liunium-agent] 检测到平台: $Rid" -ForegroundColor Cyan
    Write-Host "[liunium-agent] 下载完整版安装包: $ArchiveUrl" -ForegroundColor Cyan
    $ZipPath = Join-Path $TempDir $Archive
    Invoke-WebRequest -Uri $ArchiveUrl -OutFile $ZipPath -UseBasicParsing

    try {
        $SumsPath = Join-Path $TempDir "SHA256SUMS.txt"
        Invoke-WebRequest -Uri $SumsUrl -OutFile $SumsPath -UseBasicParsing
        $ExpectedLine = Get-Content $SumsPath | Where-Object { $_ -match "\s$([regex]::Escape($Archive))$" } | Select-Object -First 1
        if ($ExpectedLine) {
            $Expected = ($ExpectedLine -split "\s+")[0].ToLowerInvariant()
            $Actual = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($Actual -ne $Expected) {
                throw "SHA-256 校验失败: 期望 $Expected，实际 $Actual"
            }
            Write-Host "[liunium-agent] SHA-256 校验通过" -ForegroundColor Green
        }
    } catch {
        Write-Warning "未能校验 SHA256SUMS.txt: $($_.Exception.Message)"
    }

    Write-Host "[liunium-agent] 安装到: $InstallDir" -ForegroundColor Cyan
    if (Test-Path $InstallDir) {
        Remove-Item -Path $InstallDir -Recurse -Force
    }
    $ExtractDir = Join-Path $TempDir "extract"
    Expand-Archive -Path $ZipPath -DestinationPath $ExtractDir -Force
    $Inner = Get-ChildItem -Path $ExtractDir -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Copy-Item -Path (Join-Path $Inner.FullName "*") -Destination $InstallDir -Recurse -Force

    $UserPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if (-not $UserPath) { $UserPath = "" }
    $Parts = $UserPath -split ";" | Where-Object { $_ -ne "" }
    if ($Parts -notcontains $InstallDir) {
        $NewPath = (@($Parts) + $InstallDir) -join ";"
        [Environment]::SetEnvironmentVariable("Path", $NewPath, "User")
        $env:Path = "$InstallDir;$env:Path"
        Write-Host "[liunium-agent] 已将 $InstallDir 添加到用户 PATH（重启终端后全局生效）" -ForegroundColor Green
    }

    Write-Host ""
    Write-Host "[liunium-agent] 安装完成！" -ForegroundColor Green
    Write-Host "  一键体检:  liunium-agent doctor"
    Write-Host "  一键启动:  liunium-agent start"
    Write-Host "  查看模型:  liunium-agent models"
    Write-Host "  单次运行:  liunium-agent run --prompt `"你好`""
    Write-Host ""
} finally {
    if (Test-Path $TempDir) {
        Remove-Item -Path $TempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
