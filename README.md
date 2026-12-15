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
| `src/ModStudio.App` | Aplicação WPF: por enquanto splash e janela vazia com a marca. |
| `tools/ModStudio.FrameGen` | Linha de comando do gerador, grava CSV de rastreio. |
| `tests/ModStudio.Core.Tests` | Testes xUnit do núcleo, do gerador e dos mestres. |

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
modo escravo (etapa 3). Telas, mapa de registradores e gráfico de tendências (ScottPlot) entram na
etapa 4.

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
