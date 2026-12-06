#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Tạo máy ảo Hyper-V đóng vai MÁY HỌC SINH để thử QLPM. Mọi file máy ảo nằm trên ổ D:.
.DESCRIPTION
  Gen 2, Secure Boot, vTPM (đủ điều kiện Windows 11), 2 vCPU, RAM động, ổ VHDX động.
  Cần: đã bật Hyper-V (Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -All) và khởi động lại.
.EXAMPLE
  .\new-student-vm.ps1 -IsoPath D:\ISO\Win11_Eval.iso
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$IsoPath,
    [string]$Name = 'QLPM-HS1',
    [string]$Root = 'D:\HyperV',
    [string]$SwitchName = 'Default Switch',
    [int]$CpuCount = 2,
    [long]$MemoryStartup = 4GB,
    [long]$MemoryMax = 6GB,
    [long]$DiskSize = 64GB
)
$ErrorActionPreference = 'Stop'

if (-not (Get-Command New-VM -ErrorAction SilentlyContinue)) { throw 'Chưa bật Hyper-V (hoặc chưa khởi động lại sau khi bật).' }
if (-not (Test-Path $IsoPath)) { throw "Không thấy ISO: $IsoPath" }
if (Get-VM -Name $Name -ErrorAction SilentlyContinue) { throw "Máy ảo '$Name' đã tồn tại." }
if (-not (Get-VMSwitch -Name $SwitchName -ErrorAction SilentlyContinue)) { throw "Không có virtual switch '$SwitchName'." }

$vmDir = Join-Path $Root 'VMs'
$vhdDir = Join-Path $Root 'VHDs'
New-Item -ItemType Directory -Force -Path $vmDir, $vhdDir | Out-Null
# Mặc định của Hyper-V cũng chuyển sang D: cho các máy ảo sau này
Set-VMHost -VirtualMachinePath $vmDir -VirtualHardDiskPath $vhdDir

$vhd = Join-Path $vhdDir "$Name.vhdx"
New-VM -Name $Name -Generation 2 -MemoryStartupBytes $MemoryStartup -Path $vmDir `
    -NewVHDPath $vhd -NewVHDSizeBytes $DiskSize -SwitchName $SwitchName | Out-Null
Set-VM -Name $Name -ProcessorCount $CpuCount -DynamicMemory -MemoryMinimumBytes 2GB -MemoryMaximumBytes $MemoryMax `
    -AutomaticCheckpointsEnabled $false -CheckpointType Standard
Set-VMFirmware -VMName $Name -EnableSecureBoot On -SecureBootTemplate 'MicrosoftWindows'
Set-VMKeyProtector -VMName $Name -NewLocalKeyProtector
Enable-VMTPM -VMName $Name
Add-VMDvdDrive -VMName $Name -Path $IsoPath
$dvd = Get-VMDvdDrive -VMName $Name
Set-VMFirmware -VMName $Name -FirstBootDevice $dvd
Enable-VMIntegrationService -VMName $Name -Name 'Guest Service Interface'

Write-Host "Đã tạo máy ảo $Name tại $vmDir, ổ đĩa $vhd" -ForegroundColor Green
Write-Host 'Bước tiếp: Start-VM, mở vmconnect, cài Windows. Tạo 1 tài khoản admin + 1 tài khoản học sinh (standard user).'
Write-Host "Cài xong thì tạo checkpoint sạch: Checkpoint-VM -Name $Name -SnapshotName 'Sach-truoc-QLPM'"
