param([switch]$Test)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path "$fx\csc.exe")) { $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$exe = 'WenXian-CS2.exe'
& .\src\Icon.ps1 -File (Join-Path $PSScriptRoot 'src\Icon.ico')
$refs = @('/nologo','/optimize+','/codepage:65001','/utf8output','/r:System.Xaml.dll',"/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll",'/resource:src\Main.xaml,Main.xaml','/win32icon:src\Icon.ico')
& "$fx\csc.exe" @refs /target:winexe "/out:$exe" src\*.cs
if($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Output "Built $exe"
if($Test) {
  & "$fx\csc.exe" @refs /target:exe /main:WenXian.Checks /out:tests\Checks.exe src\*.cs tests\Checks.cs
  if($LASTEXITCODE -ne 0) { throw 'Test compile failed' }
  & .\tests\Checks.exe
  if($LASTEXITCODE -ne 0) { throw 'Checks failed' }
}
