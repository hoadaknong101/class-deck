<#
.SYNOPSIS
  Tạo chứng chỉ ký mã tự ký CHỈ ĐỂ DEV (CurrentUser\My, không cần admin) và in thumbprint.
.DESCRIPTION
  Máy HS sẽ không tin chứng chỉ này trừ khi được import vào Trusted Publishers/Root — chỉ làm vậy trên máy thử.
  Bản dùng thật cần chứng chỉ code signing từ CA (hoặc CA nội bộ của trường).
#>
$ErrorActionPreference = 'Stop'
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=QLPM Dev Code Signing' `
    -KeyAlgorithm ECDSA_nistP256 -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(2)
"Thumbprint: $($cert.Thumbprint)"
"Dùng: .\tools\build.ps1 -CertThumbprint $($cert.Thumbprint)"
