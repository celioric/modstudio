# Gera o Softenge ModStudio portátil: um único .exe autocontido, que roda sem instalar.
#
# Pré-requisito (só nesta máquina, não no PC de destino):
#   - SDK do .NET 10:  winget install Microsoft.DotNet.SDK.10
#
# Uso:   powershell -ExecutionPolicy Bypass -File build-portatil.ps1 [-Etapa tudo|exe|zip]
# Saída: dist\ModStudio-v<versão>-portatil.exe e .zip (o .exe + licença, para a release)
#
# -Etapa exe  só gera o .exe; -Etapa zip  só empacota o .exe que já está em dist\.
# O GitHub Actions (.github/workflows/release.yml) usa as duas separadas para assinar o .exe
# antes de colocá-lo no .zip. Sem o parâmetro, faz tudo, como antes.
#
# Feche o ModStudio que estiver rodando de dist\ antes: com o .exe aberto a cópia falha.

param([ValidateSet("tudo", "exe", "zip")][string]$Etapa = "tudo")

$ErrorActionPreference = "Stop"
$root  = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj  = Join-Path $root "src\ModStudio.App\ModStudio.App.csproj"
$props = Join-Path $root "Directory.Build.props"
$dist  = Join-Path $root "dist"
$work  = Join-Path $root "obj\portatil"

# Versão = <Version> do Directory.Build.props (a mesma que aparece na splash e em Sobre).
[xml]$xml = Get-Content $props
$version = ($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "<Version> nao encontrado em $props" }
Write-Host "Softenge ModStudio $version (portatil)"

$exe = Join-Path $dist "ModStudio-v$version-portatil.exe"

if ($Etapa -ne "zip") {
# Arquivo único com o .NET embutido. As bibliotecas nativas (SQLite, SkiaSharp, WPF) vão
# dentro e são extraídas em %TEMP%\.net na 1ª execução. Configurações, base temporária e
# erros.log ficam em ModStudio-dados\ ao lado do .exe.
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:DebugType=none `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:GenerateDocumentationFile=false -o $work
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou" }

New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item (Join-Path $work "ModStudio.exe") $exe -Force
Remove-Item $work -Recurse -Force

Write-Host ("{0}  ({1} MB)" -f $exe, [math]::Round((Get-Item $exe).Length / 1MB, 1))
}

if ($Etapa -eq "exe") { exit 0 }
if (-not (Test-Path $exe)) { throw "$exe nao existe: gere o .exe antes (-Etapa exe)" }

# .zip para download (navegadores e antivírus bloqueiam .exe baixado solto): o .exe com a
# licença e os avisos de terceiros. É o arquivo que vai na release do GitHub.
$zip   = Join-Path $dist "ModStudio-v$version-portatil.zip"
$stage = Join-Path $root "obj\portatil-zip"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe (Join-Path $stage "ModStudio-v$version-portatil.exe")
Copy-Item (Join-Path $root "LICENSE") (Join-Path $stage "LICENSE.txt")
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $stage
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $stage -Recurse -Force
Write-Host ("{0}  ({1} MB)" -f $zip, [math]::Round((Get-Item $zip).Length / 1MB, 1))
