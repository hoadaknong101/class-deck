<#
.SYNOPSIS
  Build + test + publish QLPM thành các file exe tự chứa (self-contained, single-file, win-x64).
.DESCRIPTION
  Kết quả ở artifacts\publish\{Console,Agent,Helper}. Không cần quyền admin.
  Nếu truyền -CertThumbprint thì ký Authenticode mọi exe bằng signtool (chứng chỉ trong CurrentUser\My).
.EXAMPLE
  .\tools\build.ps1
  .\tools\build.ps1 -CertThumbprint 0123ABCD... -TimestampUrl http://timestamp.digicert.com
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$CertThumbprint,
    [string]$TimestampUrl,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts\publish'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

Push-Location $root
try {
    if (-not $SkipTests) {
        dotnet test QLPM.sln -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Test thất bại, dừng build.' }
    }

    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $projects = @{ Console = 'src\QLPM.Console'; Agent = 'src\QLPM.Agent'; Helper = 'src\QLPM.Helper' }
    foreach ($name in $projects.Keys) {
        dotnet publish $projects[$name] -c $Configuration -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded `
            -o (Join-Path $out $name) --nologo
        if ($LASTEXITCODE -ne 0) { throw "Publish $name thất bại." }
    }

    if ($CertThumbprint) {
        $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
            Sort-Object FullName -Descending | Select-Object -First 1
        if (-not $signtool) { throw 'Không tìm thấy signtool.exe (cần Windows SDK).' }
        $exes = Get-ChildItem $out -Recurse -Filter 'QLPM.*.exe'
        $signArgs = @('sign', '/sha1', $CertThumbprint, '/s', 'My', '/fd', 'SHA256')
        if ($TimestampUrl) { $signArgs += @('/tr', $TimestampUrl, '/td', 'SHA256') }
        & $signtool.FullName @signArgs $exes.FullName
        if ($LASTEXITCODE -ne 0) { throw 'Ký Authenticode thất bại.' }
    } else {
        Write-Warning 'Chưa ký Authenticode (thiếu -CertThumbprint). Bản phát hành thật phải được ký.'
    }

    Get-ChildItem $out -Recurse -Filter 'QLPM.*.exe' | ForEach-Object {
        '{0,-60} {1,8:N1} MB' -f $_.FullName.Substring($root.Length + 1), ($_.Length / 1MB)
    }
} finally {
    Pop-Location
}
