# Softenge ModStudio

Ferramenta Windows para técnicos de Modbus: captura de tráfego, análise de telegramas e
modos mestre e escravo, em Modbus TCP e Modbus RTU. Substitui Modscan, Modsim e Modbus Poll.

## Estrutura

| Projeto | O que é |
| --- | --- |
| `src/ModStudio.Core` | Núcleo de protocolo e transporte (net10.0, sem WPF). |
| `src/ModStudio.Capture.Npcap` | Captura ao vivo de Modbus TCP pela placa de rede (precisa do Npcap). |
| `src/ModStudio.Storage` | Banco SQLite da sessão: telegramas e séries de valores para os gráficos. |
| `src/ModStudio.Generator` | Gerador de tráfego sintético para testes (não há capturas reais ainda). |
| `src/ModStudio.Presentation` | ViewModels e serviços das telas (net10.0, sem WPF, testados no Linux). |
| `src/ModStudio.App` | Aplicação WPF: splash, janela principal, telas, diálogos e gráfico (ScottPlot). |
| `tools/ModStudio.FrameGen` | Linha de comando do gerador, grava CSV de rastreio. |
| `tests/ModStudio.Core.Tests` | Testes xUnit do núcleo, do gerador, de mestre/escravo e da lógica das telas. |
| `build-portatil.ps1` | Gera a versão portátil em `dist\`. |
| `installer/` | Instalador Inno Setup 6, **descontinuado** (mantido só como referência). |

## Compilar e testar

```powershell
dotnet build ModStudio.slnx
dotnet test ModStudio.slnx
dotnet run --project src/ModStudio.App
dotnet run --project tools/ModStudio.FrameGen -- --ajuda
```

Abre também no Visual Studio 2022 17.14+ / 2026 (`ModStudio.slnx`). Precisa do SDK do .NET 10.

## ModStudio.Core (etapa 1)

- `Protocol/` — `ModbusPdu`, `PduBuilder` (monta pedidos e respostas dentro dos limites da norma),
  `PduDecoder` (decodifica sem lançar exceção; problemas vão para `Errors`), `PduLength` (deduz o
  tamanho do PDU pelo início, essencial no RTU), `ResponseValidator` (confere resposta × pedido),
  códigos de função e de exceção com descrição em português.
- `Rtu/` — `Crc16`, `RtuFrame`, `SerialSettings` (aceita "8N1", o mesmo formato do GRTD2000),
  `RtuTiming` (t1,5 e t3,5; valores fixos acima de 19200 bps) e `RtuFrameSplitter`, que separa o
  fluxo serial em frames por silêncio **e** por tamanho+CRC, porque no Windows e com conversores USB
  o silêncio de 3,5 caracteres não é visível. Frames incompletos ganham uma tolerância
  (`IncompleteFrameGrace`); com `StrictTiming` aponta violações de t1,5/t3,5.
- `Tcp/` — `MbapHeader`, `TcpFrame` e `TcpStreamReassembler` (segmentos → ADUs, com
  ressincronização depois de lixo).
- `Capture/` — `Telegram` (ADU com horário, origem, sentido e erros de enquadramento; é a unidade que
  o analisador, o SQLite e a exportação vão usar) e `HighResolutionClock` (Stopwatch ancorado em UTC).
- `Transport/` — `TcpMaster` e `RtuMaster` com a mesma interface `IModbusMaster`. Todos os
  telegramas, inclusive respostas atrasadas, lixo e eco, saem em `TelegramObserved`.
- `Data/RegisterCodec` — Int16/32/64, UInt, Float32/64, hex e binário, com ordens ABCD/CDAB/BADC/DCBA.

## Captura e análise (etapa 2)

- `Analysis/TelegramAnalyzer` — liga pedido à resposta. No RTU, um pedido pendente por porta e o
  sentido é deduzido pelo contexto e pelo formato (eco de 05/06 incluído; frame com CRC errado depois
  de um pedido conta como a resposta dele). No TCP, casa por conexão + Transaction ID, com vários
  pedidos em voo. Status: Ok, Exceção, Timeout, Erro de CRC, Inválida, Broadcast, Resposta sem pedido.
- `Analysis/AnalyzerStatistics` — por escravo: transações, falhas por tipo, exceções por código,
  funções, tempo de resposta mínimo/médio/máximo e taxa de sucesso.
- `Analysis/TelegramFilter` — escravo, função, sentido, canal, intervalo, só erros, só exceções,
  endereço dentro da faixa lida/escrita e busca de bytes em hex.
- `Analysis/ValueExtractor` — tira de cada transação boa os valores por endereço (bobinas, entradas,
  registradores), que viram as séries dos gráficos sem configurar nada.
- `Capture/RtuBusCapture` — escuta passiva da porta COM (nunca transmite).
- `Capture/Network` — decodificação Ethernet/VLAN/loopback/IPv4/IPv6/TCP, `TcpFlowTracker`
  (remontagem por conexão, retransmissões e fora de ordem), leitura e escrita de pcap e importador.
- `ModStudio.Capture.Npcap/NetworkCapture` — captura ao vivo com filtro BPF `tcp port 502`. Para ver
  tráfego entre outros equipamentos é preciso porta espelho (SPAN) no switch ou um TAP.
- `Export/` — CSV (`;`, UTF-8 com BOM, abre direto no Excel) e pcap. RTU vai como DLT User 0: no
  Wireshark, Preferências › Protocolos › DLT_USER › User 0 = `mbrtu`.
- `ModStudio.Storage` — `CaptureStore` (SQLite em WAL, banco temporário em `%TEMP%\ModStudio` apagado
  ao fechar, séries com redução que preserva picos) e `CaptureRecorder` (grava em lote, fora da
  thread de captura).

## Mestre e escravo (etapa 3)

- `Slave/RegisterMap` — as quatro tabelas (65536 posições cada), editáveis pela tela e pela rede,
  com faixas válidas opcionais (fora delas: exceção 02) e evento de alteração (local × remota).
- `Slave/SlaveProcessor` — responde 01–06, 07, 08/00, 0B, 0F, 10, 11, 16, 17 e 2B/0E. `SlaveBehavior`
  simula atraso, silêncio (timeout), exceção forçada e funções desabilitadas.
- `Slave/TcpSlave` e `Slave/RtuSlave` — escravo em TCP (limite de conexões, filtro de Unit ID) e em
  RTU (endereços atendidos, broadcast sem resposta, CRC errado ignorado). Publicam os telegramas.
- `Master/Poller` — leituras cíclicas (`PollDefinition`: escravo, função 01–04, endereço,
  quantidade, intervalo) com últimos valores e contadores, e escritas avulsas entre as leituras.
- `Devices/Device` — o item da barra lateral: configuração, `StartAsync`/`StopAsync` (o botão
  rápido) e `State` = Offline, Connecting, Online ou Fault, com `LastError` e reconexão automática.
  O mestre entra em falha quando não conecta, quando a conexão cai ou após N falhas seguidas no polling.
- `Devices/DeviceManager` e `ProjectFile` — a lista de devices, os telegramas de todos num evento
  só (para o analisador) e o arquivo de projeto `.modstudio` em JSON.

### O que veio do GRTD2000

O GRTD2000 usa o FluentModbus como mestre, que não expõe os frames crus nem o horário de cada
telegrama, então o núcleo tem enquadramento próprio. Do simulador (`ModbusTcpSlave`) vieram o
tratamento do PDU por função, os limites de quantidade e as exceções 01/02/03, que serão a base do
modo escravo (etapa 3). Da etapa 4 veio o gráfico de tendências com ScottPlot.WPF 5.1.58, na mesma
versão do GRTD2000.

## Interface (etapa 4)

Layout aprovado: barra lateral grafite com a lista de devices (LED de estado, resumo e botão
liga/desliga), as ferramentas e, no rodapé, Configurações e Sobre. Clique seleciona o device,
duplo clique edita, botão direito duplica ou remove.

- **Análise de telegramas** — lista ao vivo do tráfego dos devices (mestre e escravo), com filtros rápidos
  (erros, exceções, CRC, timeouts) e busca (`escravo=3 fc=16 end=40001 canal=… dir=req` ou texto/hex).
  Detalhe do telegrama com os bytes coloridos por campo. Importa pcap, exporta CSV e pcap.
- **Tabela de dados** (mestre) — uma aba por leitura cíclica, com tag por endereço (nome, tipo, ordem
  dos bytes, escala, offset, unidade e casas). Duplo clique escreve (05/06/15/16). "Enviar ao gráfico".
- **Gráficos** — com os recursos do gráfico de tendência do GRTD-2000: base de tempo (campo Tempo em
  s/min/h, atalhos 1 min a 8 h, Período… com De/Até e Tudo), ao vivo ou pausado, ◄ ► uma janela por
  vez, Zoom −/+, zoom por área, Encaixar, grade, dois cursores de leitura arrastáveis com Δ e Δt, e por
  série Atual, Mín, Máx e Média do trecho visível, ×(−1) e cor. Um eixo Y por unidade. Exporta o
  trecho em CSV e PNG com a tabela de leituras.
- **Simulador de escravo** — mapa editável, faixas válidas (fora delas exceção 02), variação
  automática (senoide, rampa, aleatório, onda quadrada, contador), atraso, sem resposta, CRC errado,
  exceção forçada, conexões TCP ativas e importação/exportação do mapa em CSV.
- **Captura (sniffer)** — porta COM em escuta passiva ou placa de rede pelo Npcap. Os telegramas capturados (e os `.pcap` abertos) aparecem na própria tela, com filtro e detalhe; não vão para a Análise.
- **Estatísticas** — por escravo, como no analisador.
- **Projetos** — `.modstudio` guarda devices, leituras, tags, faixas, simulações e valores do escravo
  (Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S) e lista de recentes na faixa do projeto.

Configurações do programa (notação de endereço Modicon 40001 ou protocolo 0-based, timeouts do
analisador, portas TCP do sniffer, retenção) ficam em `ModStudio-dados\settings.json`, ao lado do
`.exe` portátil. Rodando pelo `dotnet run`, ficam em `%APPDATA%\Softenge\ModStudio\settings.json`.

## Versão portátil

A distribuição é **só portátil** (decidido em 16/12/2026): um único `.exe`, sem instalação.

```powershell
powershell -ExecutionPolicy Bypass -File build-portatil.ps1
```

Saída: `dist\ModStudio-v<versão>-portatil.exe` (~71 MB, leva o .NET junto; o PC de destino não
precisa de nada). A versão vem de `<Version>` em `Directory.Build.props`.

- Roda de qualquer pasta, inclusive pendrive, sem administrador.
- Grava configurações, base temporária e `erros.log` em `ModStudio-dados\` ao lado do `.exe`; se
  essa pasta não aceitar escrita, usa as pastas do usuário (`%APPDATA%`, `%TEMP%`).
- Na 1ª execução o .NET extrai ~23 MB de bibliotecas nativas em `%TEMP%\.net` (pode ser apagado;
  é recriado quando preciso). Por isso a primeira abertura demora um pouco mais.
- Ao abrir, apaga bases temporárias de sessões que não fecharam direito.
- Duplo clique em `.modstudio`: Configurações › Arquivos de projeto › "Abrir .modstudio com este ModStudio"
  (grava em HKCU, sem administrador). Se o `.exe` mudar de pasta, a associação é corrigida ao abrir.
  Não cria atalhos.
- Uma publicação em pasta também vira portátil com um arquivo `modstudio.portable` ao lado do executável.

O Npcap não vai junto (a licença gratuita não permite redistribuir). Sem ele só a captura de rede
fica indisponível; as telas Captura e Sobre avisam e oferecem abrir https://npcap.com/#download.

O instalador antigo (`installer/`, Inno Setup) não é mais gerado. Se voltar a ser usado, não troque
o `AppId` em `installer/ModStudio.iss`.

## Gerador de frames

```powershell
dotnet run --project tools/ModStudio.FrameGen -- --transporte rtu --transacoes 1000 --baud 19200 --formato 8E1 --seed 7 --saida rtu.csv
dotnet run --project tools/ModStudio.FrameGen -- --transporte tcp --transacoes 500 --sem-falhas --saida tcp.csv
```

Falhas injetadas (com taxa configurável): exceção, sem resposta, CRC errado, frame truncado, ruído e
byte count incoerente. A coluna `falha` do CSV é o gabarito para testar o analisador. Com
`--pcap arquivo.pcap` grava também em pcap, para abrir no Wireshark ou testar o importador.

## Marca

Identidade visual Softenge Reports (`Marca/`). Cores em `src/ModStudio.App/Brand.xaml`. O ícone usa o
símbolo sobre fundo papel arredondado (contraste na barra de tarefas escura) e o símbolo reduzido
abaixo de 32 px, como pede o manual.

## Licença

O código-fonte do Softenge ModStudio está sob a licença **MIT** (veja [`LICENSE`](LICENSE)).
Os componentes de terceiros e suas licenças estão em [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

- **Marca:** os nomes Softenge, Softenge Reports e Softenge ModStudio, os logotipos, o símbolo, os
  ícones e a imagem da splash (arquivos em `src/ModStudio.App/Assets/`) **não estão cobertos pela
  MIT**. Quem distribuir uma versão modificada deve trocar o nome e essas imagens. O manual da marca
  (`Marca/`) não faz parte do repositório.
- **Npcap:** tem licença própria e **não é redistribuído** com o ModStudio. Para capturar Modbus TCP
  pela placa de rede, instale o Npcap em https://npcap.com (gratuito em até 5 máquinas; distribuição
  junto com outro software exige a licença OEM). Sem ele, o resto do programa funciona normalmente.
