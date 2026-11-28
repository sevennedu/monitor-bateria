# Monitor de Bateria

Mostra a bateria do mouse e do fone sem fio (2.4G) na barra de tarefas do Windows, com aviso de bateria fraca.

- Porcentagem de cada periférico na barra de tarefas, ao lado do relógio, com ⚡ quando está carregando
- Ícone na bandeja com o número da bateria
- Aviso do Windows quando a bateria cai abaixo de 10%, 20% ou 30% (você escolhe)
- Painel com os detalhes e personalização: cor, intervalo de atualização, qual número aparece na bandeja, mostrar ou não na barra
- Inicia com o Windows (opcional)
- Leve: um único `.exe` de ~45 KB, sem instalar nada além dele

## Dispositivos suportados

| Dispositivo | Receptor USB (VID:PID) |
|---|---|
| Mouse Attack Shark / família Ardor 2.4G | `1D57:FA60` |
| Fone MCHOSE V9 PRO | `291D:385D` |

Outros aparelhos não aparecem. Os protocolos estão documentados em [`Devices.cs`](Devices.cs); para adicionar um novo, crie uma classe que herde de `Dispositivo`.

## Download e uso

1. Baixe o `MonitorBateria.exe` na página de [Releases](../../releases/latest).
2. Abra o arquivo. O ícone aparece na bandeja e a bateria aparece na barra de tarefas.
3. Clique no ícone ou na barra para abrir o painel; a engrenagem ⚙ abre as personalizações.

O executável não tem assinatura digital, então o Windows SmartScreen pode avisar na primeira vez: clique em **Mais informações → Executar assim mesmo**. Se preferir, compile você mesmo (abaixo).

Requer Windows 10 ou 11 (usa o .NET Framework 4.8 que já vem no sistema).

## Compilar a partir do código

Não precisa instalar nada: o script usa o compilador C# que já vem no Windows.

```powershell
powershell -ExecutionPolicy Bypass -File instalar.ps1
```

Ele compila, roda o autoteste (`MonitorBateria.exe --teste`), instala em `%LOCALAPPDATA%\Programs\MonitorBateria`, cria atalhos no Menu Iniciar e na Área de Trabalho e ativa o início com o Windows.

## Arquivos

- `App.cs` – início do programa, ícone da bandeja e painel
- `Barra.cs` – a faixa com as porcentagens na barra de tarefas
- `Devices.cs` – leitura da bateria de cada aparelho
- `Hid.cs` – acesso aos receptores USB (HID) pela API do Windows
- `Config.cs` – configurações (`config.ini`) e registro de erros (`erros.log`), salvos ao lado do `.exe`

## Licença

[MIT](LICENSE)
