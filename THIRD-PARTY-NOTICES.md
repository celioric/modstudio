# Componentes de terceiros

O Softenge ModStudio usa os componentes abaixo, distribuídos junto com o programa (inclusive dentro
do `.exe` portátil). Cada um segue a sua própria licença; o texto completo está no endereço indicado.
Versões conferidas no commit que adicionou este arquivo (`dotnet list package --include-transitive`).

| Componente | Versão | Licença | Fonte |
| --- | --- | --- | --- |
| .NET Runtime, WPF, System.IO.Ports | 10.0 | MIT | https://github.com/dotnet/runtime · https://github.com/dotnet/wpf |
| CommunityToolkit.Mvvm | 8.4.0 | MIT | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Data.Sqlite | 10.0.16 | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw (bundle_e_sqlite3, core, provider, lib) | 2.1.14 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLite (e_sqlite3) | — | Domínio público | https://www.sqlite.org/copyright.html |
| SharpPcap | 6.3.1 | MIT | https://github.com/dotpcap/sharppcap |
| PacketDotNet | 1.4.8 | MPL-2.0 | https://github.com/dotpcap/packetnet |
| ScottPlot, ScottPlot.WPF | 5.1.58 | MIT | https://github.com/ScottPlot/ScottPlot |
| SkiaSharp (e Views.WPF, HarfBuzz, NativeAssets) | 3.119.0 | MIT | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp | 8.3.1.1 | MIT | https://github.com/mono/SkiaSharp |
| OpenTK | 4.9.4 | MIT | https://github.com/opentk/opentk |
| OpenTK.GLWpfControl | 4.3.3 | MIT | https://github.com/opentk/GLWpfControl |
| GLFW (OpenTK.redist.glfw) | 3.4.0.44 | zlib/libpng | https://www.glfw.org/license.html |

Só para os testes (não vão no programa): xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT).

## Observações

- **PacketDotNet (MPL-2.0)** é usado sem modificações, como biblioteca. O código-fonte está no
  endereço acima, como pede a MPL.
- **SQLitePCLRaw (Apache-2.0)**: o aviso de copyright e a licença estão no repositório do projeto.
- **Npcap não faz parte do ModStudio** e não é redistribuído. Ele tem licença própria (Npcap License,
  da Insecure.Com LLC): uso gratuito em até 5 máquinas e redistribuição só com a licença OEM.
  O usuário instala o Npcap por conta própria, em https://npcap.com. Sem ele, só a captura de rede
  fica desabilitada.
