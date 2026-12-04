# Builds Lifeweaver into .\publish as one self-contained exe (no .NET runtime needed on the target PC)
# and installs it (one UAC prompt: the exe elevates itself).
# -NoInstall: publish only.
param([switch]$NoInstall)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $dotnet = if (Get-Command dotnet -ErrorAction SilentlyContinue) { 'dotnet' } else { 'C:\Program Files\dotnet\dotnet.exe' }

    # Start clean so no leftovers (e.g. a .pdb from an older build) end up next to the exe.
    if (Test-Path publish) { Remove-Item publish -Recurse -Force }

    # No IncludeNativeLibrariesForSelfExtract: it would extract DLLs to a user-writable %TEMP% folder that the
    # elevated app then loads. Without it the publish still yields the exe alone (the runtime's native parts are
    # linked into the single-file host); the check below keeps it that way.
    & $dotnet publish src/Lifeweaver -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)" }
    $extra = Get-ChildItem publish | Where-Object Name -ne 'Lifeweaver.exe'
    if ($extra) { throw "publish produced files besides Lifeweaver.exe (the installer copies only the exe): $($extra.Name -join ', ')" }

    if (-not $NoInstall) {
        Start-Process (Join-Path $PSScriptRoot 'publish\Lifeweaver.exe') -ArgumentList '--install'
    }
}
finally {
    Pop-Location
}
