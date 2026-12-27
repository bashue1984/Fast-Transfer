param(
    [Parameter(Mandatory = $true)][string]$SourceDirectory,
    [Parameter(Mandatory = $true)][string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$source = (Get-Item -LiteralPath $SourceDirectory -ErrorAction Stop).FullName
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
if ([IO.Path]::GetExtension($output) -ine '.exe' -or
    $output.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose an EXE output path outside the folder containing the three application files.'
}
foreach ($name in 'Fast Transfer.exe', 'Fast Transfer.exe.config', 'README.txt') {
    $file = Get-Item -LiteralPath (Join-Path $source $name)
    if ($file.PSIsContainer -or $file.Length -eq 0) { throw "Missing or empty application file $name" }
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/debug-', '/warn:4',
    ('/out:' + $output), ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest')),
    '/reference:System.dll', '/reference:System.Core.dll',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    '/resource:Fast Transfer.exe,Payload.Executable',
    '/resource:Fast Transfer.exe.config,Payload.Config',
    '/resource:README.txt,Payload.Readme',
    (Join-Path $PSScriptRoot 'AssemblyInfo.cs'), (Join-Path $PSScriptRoot 'PortableSetup.cs')
)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
Push-Location -LiteralPath $source
try {
    & $compiler @options
    if ($LASTEXITCODE -ne 0) { throw 'Portable installer compilation failed.' }
}
finally { Pop-Location }
Get-FileHash -LiteralPath $output -Algorithm SHA256
