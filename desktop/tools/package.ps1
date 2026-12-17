#Requires -Version 7
param([string] $OutputDirectory = "$PSScriptRoot\..\publish")

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$project = "$root\desktop\src\Shijian.App\Shijian.App.csproj"
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$output = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
$zip = Join-Path $output.FullName "Shijian-$version-win-x64.zip"
if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath "$zip.sha256")) {
    throw 'Package already exists. Specify a new -OutputDirectory.'
}

$stage = [IO.Directory]::CreateTempSubdirectory('Shijian-package-').FullName
try {
    dotnet publish $project -c Release -r win-x64 --self-contained false `
        -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -o $stage
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

    $expected = @(
        'Shijian.exe', 'Shijian.Shell.dll', 'Shijian.UI.exe', 'Shijian.UI.dll',
        'Shijian.UI.deps.json', 'Shijian.UI.runtimeconfig.json',
        'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
        'SharpGen.Runtime.dll', 'SharpGen.Runtime.COM.dll', 'Vortice.Mathematics.dll',
        'Vortice.Direct3D11.dll', 'Vortice.DirectX.dll', 'Vortice.DXGI.dll'
    )
    $diff = Compare-Object $expected (Get-ChildItem -LiteralPath $stage -Force).Name
    if ($diff) { throw "Review changed package contents: $($diff.InputObject -join ', ')" }
    Copy-Item -LiteralPath "$root\desktop\使用说明.txt","$root\THIRD-PARTY-NOTICES.txt" -Destination $stage
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Get-Item -LiteralPath $zip,"$zip.sha256"
}
finally {
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ((Split-Path $stage -Leaf) -like 'Shijian-package-*' -and
        [IO.Path]::GetFullPath($stage).StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
