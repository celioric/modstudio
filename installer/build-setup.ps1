# Gera o instalador do Softenge ModStudio e a versão portátil (um único .exe).
# DESCONTINUADO (16/12/2026): a distribuição é só portátil, gerada por build-portatil.ps1 na raiz.
# Mantido como referência; não é mais executado.
#
# Pré-requisitos (só nesta máquina, não no PC de destino):
#   - SDK do .NET 10:  winget install Microsoft.DotNet.SDK.10
#   - Inno Setup 6:    winget install JRSoftware.InnoSetup
#
# Uso:  powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1
# Saída: installer\build\setup\ModStudio-Setup-<versão>.exe
#        installer\build\ModStudio-v<versão>-portatil.exe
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

# 3. Portátil: um único .exe autocontido, roda sem instalar (pendrive, PC sem permissão de
#    administrador). Grava configurações e base temporária em ModStudio-dados\ ao lado dele.
#    As bibliotecas nativas (SQLite, SkiaSharp, WPF) vão dentro e são extraídas na 1ª execução.
$portableDir = Join-Path $build "portable"
if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:DebugType=none `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:GenerateDocumentationFile=false -o $portableDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (portatil) falhou" }
# O .zip em pasta das versões anteriores foi substituído pelo .exe único.
Get-ChildItem $build -Filter "ModStudio-v*-win-x64.zip" -ErrorAction SilentlyContinue | Remove-Item -Force
$portable = Join-Path $build "ModStudio-v$version-portatil.exe"
Copy-Item (Join-Path $portableDir "ModStudio.exe") $portable -Force

$setup = Join-Path $build "setup\ModStudio-Setup-$version.exe"
foreach ($f in @($setup, $portable)) {
    $len = (Get-Item $f).Length
    Write-Host ("{0}  ({1} MB)" -f $f, [math]::Round($len / 1MB, 1))
}
