# Monitor de Bateria

Mostra a bateria de mouses, fones e teclados sem fio (2.4G e Bluetooth) na barra de tarefas do Windows, com aviso de bateria fraca.

- Porcentagem de cada periférico na barra de tarefas, ao lado do relógio, com ⚡ quando está carregando
- Ícone na bandeja: passe o mouse para ver todos os níveis, clique para abrir o painel
- Aviso do Windows quando a bateria cai abaixo de 10%, 20% ou 30% (você escolhe)
- Painel com os detalhes e personalização: cor, intervalo de atualização, mostrar ou não na barra
- Mini player do Spotify na barra de tarefas, ao lado da bateria, e no painel: capa, música, voltar, tocar/pausar, avançar e barra para pular a música (aparece só com o Spotify aberto). Na barra de tarefas também tem o volume do Spotify: por padrão o do mixer do Windows; em *Personalizar → Volume do Spotify* dá para conectar a conta e usar o volume do próprio Spotify (API oficial, exige Premium e um app grátis em developer.spotify.com)
- Inicia com o Windows (opcional)
- Leve: um único `.exe` de ~45 KB, sem instalar nada além dele

### Novidades da 1.9
- Com a conta do Spotify conectada: ♥ para curtir, aleatório e repetir, o player mostra o que toca em qualquer aparelho (celular, TV, Echo), e o botão direito no player abre o menu com *Tocar em* (trocar o aparelho), *Playlists* e as próximas músicas da fila (também na dica ao passar o mouse).
- Aviso discreto com a capa quando a música troca (desligável em Personalizar).
- Histórico da bateria: gráfico das últimas 24 h em cada dispositivo e a estimativa de quanto a carga ainda dura.
- Atualização automática: o painel avisa quando sai uma versão nova no GitHub e atualiza com um clique.

## Dispositivos suportados

Não existe um padrão único: cada marca de receptor 2.4G usa o seu próprio protocolo. O programa reconhece sozinho o que estiver conectado e só mostra os aparelhos que encontrar.

| Tipo | O que funciona | Situação |
|---|---|---|
| **Bluetooth, qualquer marca** | Fones, mouses, teclados e controles cuja bateria aparece em *Configurações → Bluetooth* do Windows | Usa o dado do próprio Windows |
| **Logitech** | Receptores Unifying, Lightspeed (linha G) e Bolt, e aparelhos ligados direto no USB, via protocolo HID++ 2.0 | Experimental: feito a partir da documentação pública do protocolo, ainda sem teste em aparelho real |
| Mouse Attack Shark X11, X5 e outros com chip Xenta (R1, X3, X6...) | Receptor 2.4G `1D57:FA60` ou mouse no cabo USB (`1D57:FA55`) | Testado no X11 |
| Fone MCHOSE V9 PRO | Receptor `291D:385D` | Testado |

Ainda **não** suporta os receptores próprios de Razer, Corsair, SteelSeries, HyperX e outras marcas, nem aparelhos que só mostram a bateria no programa do fabricante. Os protocolos estão em [`Devices.cs`](Devices.cs): para adicionar um aparelho, crie uma classe que herde de `DispositivoHid`. Se o seu aparelho não aparece, abra uma *issue* com a marca, o modelo e o VID:PID do receptor (Gerenciador de Dispositivos → Propriedades → Detalhes → IDs de hardware).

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
- `Devices.cs` – leitura da bateria de cada aparelho (receptores USB e Logitech)
- `Bluetooth.cs` – bateria de aparelhos Bluetooth informada pelo Windows
- `Spotify.cs` – mini player do Spotify pela sessão de mídia do Windows (sem login)
- `Volume.cs` – volume do Spotify no mixer do Windows
- `Extras.cs` – aviso de música nova, histórico da bateria e atualização automática
- `SpotifyConta.cs` – login no Spotify (OAuth PKCE) e volume pela API
- `Hid.cs` – acesso aos receptores USB (HID) pela API do Windows
- `Config.cs` – configurações (`config.ini`) e registro de erros (`erros.log`), salvos ao lado do `.exe`

## Licença

[MIT](LICENSE)
