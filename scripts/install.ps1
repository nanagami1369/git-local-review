<#
.SYNOPSIS
このリポジトリのソースから lr をビルドして入れる。更新にも使う。

.DESCRIPTION
checkout しているソースを dotnet publish（フレームワーク依存）でインストール先に発行し、ユーザーの PATH に追加する。
同じソースのスキル（claude/skills/local-review）を Claude Code のスキルのフォルダーにコピーする。

.PARAMETER InstallDirectory
lr.exe を置くフォルダー。省略すると %LOCALAPPDATA%\Programs\LocalReview。

.EXAMPLE
pwsh -ExecutionPolicy Bypass -File scripts\install.ps1

.EXAMPLE
pwsh -ExecutionPolicy Bypass -File scripts\install.ps1 -InstallDirectory D:\Tools\LocalReview
#>
param(
    [string] $InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\LocalReview')
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path $PSScriptRoot -Parent
$InstallDirectory = [IO.Path]::GetFullPath($InstallDirectory)
$executablePath = Join-Path $InstallDirectory 'lr.exe'

# 起動中の lr.exe は上書きできないので、先に止めてもらう。
$running = Get-Process lr -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $executablePath }
if ($running) {
    throw "lr が起動中です（PID $($running.Id -join ', ')）。lr stop を実行してから、やり直してください。"
}

# AOT は C++ のビルドツールが要るので、フレームワーク依存で発行する。
dotnet publish (Join-Path $repositoryRoot 'src\LocalReview.Cli') -c Release -o $InstallDirectory -p:PublishAot=false
if ($LASTEXITCODE -ne 0) {
    throw "ビルドに失敗しました（dotnet の終了コード $LASTEXITCODE）。"
}

# 作業ツリーごとにサーバーを動かしていたころのデータ。PR 方式では引き継がないので消す。
$oldInstances = Join-Path $env:LOCALAPPDATA 'LocalReview\instances'
if (Test-Path $oldInstances) {
    Remove-Item $oldInstances -Recurse -Force
    Write-Host "作業ツリー単位だった以前のデータ（$oldInstances）を削除しました。"
}

$skillDirectory = Join-Path $HOME '.claude\skills\local-review'
New-Item -ItemType Directory -Force $skillDirectory | Out-Null
Copy-Item (Join-Path $repositoryRoot 'claude\skills\local-review\*') $skillDirectory -Recurse -Force

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$entries = @(if ($userPath) { $userPath -split ';' | Where-Object { $_ } })
if ($entries -notcontains $InstallDirectory) {
    [Environment]::SetEnvironmentVariable('Path', (($entries + $InstallDirectory) -join ';'), 'User')
    Write-Host "PATH に $InstallDirectory を追加しました。新しく開いたターミナルと Claude Code から lr を使えます。"
}

Write-Host "lr を $InstallDirectory に入れました。"
Write-Host "スキルを $skillDirectory に入れました。"
