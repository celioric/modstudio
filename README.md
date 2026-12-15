# Softenge ModStudio

Ferramenta Windows para técnicos de Modbus: captura de tráfego, análise de telegramas e
modos mestre e escravo, em Modbus TCP e Modbus RTU. Substitui Modscan, Modsim e Modbus Poll.

## Estrutura

| Projeto | O que é |
| --- | --- |
| `src/ModStudio.Core` | Núcleo de protocolo e transporte (net10.0, sem WPF). |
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
byte count incoerente. A coluna `falha` do CSV é o gabarito para testar o analisador.

## Marca

Identidade visual Softenge Reports (`Marca/`). Cores em `src/ModStudio.App/Brand.xaml`. O ícone usa o
símbolo sobre fundo papel arredondado (contraste na barra de tarefas escura) e o símbolo reduzido
abaixo de 32 px, como pede o manual.
