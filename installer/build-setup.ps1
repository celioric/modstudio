# Gera o instalador do Softenge ModStudio (e o .zip portátil).
#
# Pré-requisitos (só nesta máquina, não no PC de destino):
#   - SDK do .NET 10:  winget install Microsoft.DotNet.SDK.10
#   - Inno Setup 6:    winget install JRSoftware.InnoSetup
#
# Uso:  powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1
# Saída: installer\build\setup\ModStudio-Setup-<versão>.exe
#        installer\build\ModStudio-v<versão>-win-x64.zip
#
# Feche o ModStudio antes: com o .exe aberto o publish não consegue sobrescrever.

$ErrorActionPreference = "Stop"
$here  = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = [System.IO.Path]::GetFullPath((Join-Path $here ".."))
$proj  = Join-Path $root "src\ModStudio.App\ModStudio.App.csproj"
$props = Join-Path $root "Directory.Build.props"
$build = [System.IO.Path]::GetFullPath((Join-Path $here "build"))

# Versão = <Version> do Directory.Build.props (a mesma que aparece na splash e em Sobre).
[xml]$xml = Get-Content $props
$version = ($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "<Version> nao encontrado em $props" }
Write-Host "Softenge ModStudio $version"

# 1. Publica em pasta, com o .NET embutido (o PC de destino não precisa de nada).
#    Pasta e não arquivo único: as bibliotecas nativas (SQLite, SkiaSharp) ficam sem extração.
$publish = Join-Path $build "publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:DebugType=none -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou" }

# 2. Inno Setup.
$iscc = @(
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 nao encontrado. Instale com: winget install JRSoftware.InnoSetup" }

& $iscc /Q "/DAppVersion=$version" "/DBuildDir=$build" (Join-Path $here "ModStudio.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC falhou" }

# 3. Zip portátil (mesmo conteúdo, sem instalar).
$zip = Join-Path $build "ModStudio-v$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publish "*") -DestinationPath $zip

$setup = Join-Path $build "setup\ModStudio-Setup-$version.exe"
foreach ($f in @($setup, $zip)) {
    $len = (Get-Item $f).Length
    Write-Host ("{0}  ({1} MB)" -f $f, [math]::Round($len / 1MB, 1))
}
