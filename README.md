# Softenge ModStudio

Ferramenta para Windows que testa, simula e analisa redes **Modbus TCP** e **Modbus RTU**.
Feita para técnicos de automação, substitui Modscan, Modsim e Modbus Poll numa só janela.

![ModStudio: tela Telegramas Modbus](docs/img/modstudio.jpg)

## Recursos

- **Master (Data Client)**: leituras cíclicas, escrita com duplo clique e tags com nome, formato
  (int, float, ordem dos bytes), escala e unidade.
- **Slave (Data Server)**: simula um equipamento, com mapa editável, faixas válidas, valores que
  variam sozinhos e falhas simuladas (atraso, timeout, CRC errado, exceção).
- **Telegramas Modbus**: tráfego ao vivo com pedido e resposta casados, tempos, erros de CRC,
  exceções, filtros e os bytes de cada telegrama coloridos por campo.
- **Captura (sniffer)**: escuta passiva da porta serial ou da placa de rede, com importação e
  exportação de `.pcap` (Wireshark).
- **Gráficos de tendência**: cursores de leitura, zoom, estatísticas do trecho e exportação em
  CSV e PNG.
- **Projetos** `.modstudio`, temas claro e escuro, ajustes avançados de tempo para RTU.

## Download

Baixe o `ModStudio-v<versão>-portatil.zip` em
[Releases](https://github.com/celioric/modstudio/releases) e extraia o `.exe`. É um arquivo único,
sem instalação e sem administrador: roda de qualquer pasta, inclusive de um pendrive.
Windows 10 ou 11, 64 bits.

Para capturar Modbus TCP pela placa de rede, instale o [Npcap](https://npcap.com). Sem ele, todo o
resto funciona.

## Compilar

Precisa do [SDK do .NET 10](https://dotnet.microsoft.com/download).

```powershell
dotnet build ModStudio.slnx
dotnet test ModStudio.slnx
dotnet run --project src/ModStudio.App

# versão portátil em dist\
powershell -ExecutionPolicy Bypass -File build-portatil.ps1
```

| Pasta | Conteúdo |
| --- | --- |
| `src/ModStudio.Core` | Protocolo, transporte TCP/RTU, Master, Slave e analisador |
| `src/ModStudio.Capture.Npcap` | Captura de rede (Npcap) |
| `src/ModStudio.Storage` | Banco temporário SQLite dos telegramas e gráficos |
| `src/ModStudio.Presentation` | Lógica das telas |
| `src/ModStudio.App` | Aplicação WPF |
| `src/ModStudio.Generator`, `tools/` | Gerador de tráfego sintético para testes |
| `tests/` | Testes xUnit |

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- Committers and reviewers: [celioric](https://github.com/celioric)
- Approvers: [celioric](https://github.com/celioric)

Privacy policy: this program will not transfer any information to other networked systems unless
specifically requested by the user or the person installing or operating it. (O ModStudio só se
comunica com os equipamentos Modbus e as interfaces que o próprio usuário configura.)

Como o build e a assinatura funcionam: [docs/assinatura](docs/assinatura/README.md).

## Licença

Código sob a licença [MIT](LICENSE). Componentes de terceiros em
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Os nomes Softenge e Softenge ModStudio, os logotipos, os ícones e a imagem de abertura
(`src/ModStudio.App/Assets/`) **não fazem parte da licença MIT**. Quem distribuir uma versão
modificada deve trocar o nome e essas imagens.

O Npcap tem licença própria e não é distribuído com o ModStudio.

---

[www.softenge.com.br](https://www.softenge.com.br) · contato@softenge.com.br
