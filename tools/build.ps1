[CmdletBinding()]
param([string] $Python = 'python')
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw '找不到 .NET Framework 4.x 的 64 位 C# 编译器。'
}
$pythonExe = (Get-Command $Python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$options = @('-I','-B','-X','utf8','tools\package.py')




Push-Location -LiteralPath $repo
try {
    & $pythonExe @options
    if ($LASTEXITCODE -ne 0) { throw '打包失败，请检查 Python 版本及输入文件。' }
    $compilerArgs = @(
        '/nologo', '/platform:x64', '/target:winexe', '/optimize+', '/codepage:65001',
        '/out:build\KuroTwin.exe', '/win32icon:build\launcher.ico', '/win32manifest:src\app.manifest',
        '/resource:build\payload.zip,payload.zip', '/resource:src\Window.xaml,Window.xaml',
        '/resource:build\launcher.ico,launcher.ico',
        '/resource:src\baseline.json,baseline.json',
        '/r:System.Core.dll',
        '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll',
        '/r:System.Web.Extensions.dll', '/r:Microsoft.CSharp.dll', '/r:System.Xaml.dll',
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
        "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\PresentationFramework.dll",
        'src\Core.cs', 'src\Official.cs', 'src\Channel.cs', 'src\Guard.cs', 'src\Window.cs'
    )
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw 'C# 编译失败。' }
    $target = Join-Path $repo 'build\KuroTwin.exe'
    Write-Output "已生成 $target"
    Write-Output "SHA-256  $((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash)"
} finally {
    Pop-Location
}

