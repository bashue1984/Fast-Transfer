param([string]$OutputDirectory, [switch]$CheckPaths)
$ErrorActionPreference = 'Stop'
$sourceRoot = $PSScriptRoot
$outputRoot = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $sourceRoot 'out\Fast Transfer' }
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$inputs = @(
    'AssemblyInfo.cs', 'Program.cs', 'TransferEngine.cs', 'BandwidthController.cs',
    'DeleteController.cs', 'IncomingPaths.cs', 'PathEntryDialog.cs',
    'ListedPathMaintenance.cs', 'PathReportClipboard.cs', 'DuplicateCopyFinder.cs',
    'DuplicateCopyDialog.cs', 'FileRenameEngine.cs', 'FileRenameDialog.cs'
) | ForEach-Object { Join-Path $sourceRoot $_ }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /debug- /warn:4 ('/win32manifest:' + (Join-Path $sourceRoot 'app.manifest')) ('/out:' + (Join-Path $outputRoot 'Fast Transfer.exe')) /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Runtime.Serialization.dll @inputs
if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed.' }
Copy-Item -LiteralPath (Join-Path $sourceRoot 'Fast Transfer.exe.config') -Destination $outputRoot -Force
Copy-Item -LiteralPath (Join-Path $sourceRoot 'README.txt') -Destination $outputRoot -Force
Get-FileHash -LiteralPath (Join-Path $outputRoot 'Fast Transfer.exe')
if ($CheckPaths) {
    $checkRoot = Join-Path $sourceRoot 'out\checks'
    New-Item -ItemType Directory -Path $checkRoot -Force | Out-Null
    $checkExe = Join-Path $checkRoot 'PathEntryChecks.exe'
    & $compiler /nologo /target:exe /main:FastTransfer.PathEntryChecks /platform:x64 /warn:4 ('/out:' + $checkExe) /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Runtime.Serialization.dll @inputs (Join-Path $sourceRoot 'PathEntryChecks.cs') (Join-Path $sourceRoot 'IncomingPathChecks.cs') (Join-Path $sourceRoot 'DeleteCompletionChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Path check compilation failed.' }
    & $checkExe
    if ($LASTEXITCODE -ne 0) { throw 'Path checks failed.' }
}
