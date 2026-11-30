<img src="docs/icon/source.png" width="76" align="right" alt="" />

# VitalsCPU

**Português (BR)** · [English](README.md)

Um overlay click-through para Windows que mostra o que a sua máquina está fazendo agora —
CPU, memória, temperatura e os três processos mais pesados de CPU e de memória — e guarda
um histórico do dia pequeno o bastante para colar numa conversa com uma IA e perguntar o
que comeu o seu dia.

![O layout card sobre a área de trabalho](docs/images/card.png)

Ele nunca rouba o foco e nunca aparece no Alt+Tab. Arraste para onde quiser, ou ligue o
`clickThrough` e ele fica invisível para o mouse — veja
[Click-through, e o preço dele](#click-through-e-o-preço-dele).

## Dois layouts

**`card`** — um painel translúcido pequeno, cerca de 196 × 147 px no tamanho normal, com as
seis leituras e um sparkline de 60 amostras abaixo do número de CPU. A configuração de
tamanho leva para 167 × 125 px (compacto) ou 245 × 184 px (grande).

**`strip`** — uma linha para a borda superior da tela, cerca de 22 px de altura, com os três
números principais e a lista de CPU na mesma linha.

![O layout strip](docs/images/strip.png)

Âmbar significa que um valor cruzou o limite configurado, e esse número também pulsa —
devagar, não é um strobo — porque cor sozinha é fácil de não perceber no canto do olho.
Nada mais no widget é âmbar e nada mais se move; esse é todo o ponto.

## Instalação

Portátil. Baixe `VitalsCPU-win-x64.zip` (cerca de 70 MB) nas
[releases](https://github.com/Danrrodrigues/VitalsCPU/releases), descompacte em qualquer
lugar e rode o `VitalsCPU.exe`. É um executável único self-contained — sem runtime .NET
para instalar, sem instalador, sem escrita no registro a menos que você ligue "Iniciar com
o Windows".

O exe descompactado tem uns 170 MB, porque carrega o runtime .NET inteiro e o WPF. Ele
deliberadamente **não** é comprimido in-place: um single file comprimido precisa se
descomprimir na RAM a cada inicialização, o que medimos em **+75 MB de memória privada,
permanentemente** — um péssimo negócio para um widget que existe para te dizer o que está
comendo sua memória. O zip cuida da compressão para o download; o arquivo em disco continua
memory-mapped.

Se você já tem o .NET 10 Desktop Runtime e prefere um executável de ~5 MB, publique
framework-dependent:

```powershell
dotnet publish src/VitalsCPU -c Release -r win-x64 --no-self-contained -o publish
```

### O único diálogo

Na execução em que ainda não existe arquivo de configuração — primeiro uso, ou um unzip
novo — ele faz duas perguntas e nunca mais pergunta:

![O diálogo de primeira execução](docs/images/welcome.png)

As duas caixas começam desmarcadas, porque caixa pré-marcada num diálogo que existe para
perguntar não é perguntar. De um jeito ou de outro, as duas também estão em Settings e na
bandeja depois. Nada mais neste app é prompt: sem instalador, sem aviso de atualização, sem
pedido de elevação.

Para desinstalar: clique no **×** do widget (ou Sair, na bandeja) e apague a pasta. As
configurações e o histórico ficam em `%LOCALAPPDATA%\VitalsCPU\` e podem ir junto. O "iniciar
com o Windows" deixa um valor em `HKCU\…\Run` e a entrada do menu Iniciar deixa um `.lnk` em
`%APPDATA%\Microsoft\Windows\Start Menu\Programs` — desmarque os dois antes de apagar a
pasta, ou apague na mão.

### Compilar do código-fonte

```powershell
git clone https://github.com/Danrrodrigues/VitalsCPU
cd VitalsCPU
./scripts/selfcheck.ps1            # a suíte de testes inteira
dotnet publish src/VitalsCPU -c Release -r win-x64 --self-contained -o publish
```

Precisa do .NET 10 SDK. Windows 10 1809+ ou Windows 11, x64.

## Por que a temperatura quase sempre mostra `—`, e como resolver

**Isso é uma limitação do Windows, não um bug do app.** O Windows não expõe temperatura de
CPU para programas comuns. Todo o resto aqui — CPU, memória, as listas de processos — não
precisa de privilégio nenhum e sempre funciona.

**Primeira coisa a tentar: rodar o exe como administrador.** As duas formas de ler
temperatura precisam disso. O VitalsCPU nunca pede elevação sozinho e nunca mostra prompt;
quando não tem leitura ele mostra `—` e escreve uma linha dizendo o porquê em
`%LOCALAPPDATA%\VitalsCPU\vitalscpu.log`.

Duas fontes são tentadas, nesta ordem:

1. **O driver kernel do
   [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — a
   leitura melhor, porque é o sensor de package no próprio die da CPU. É também a que mais
   frequentemente não carrega: precisa de administrador, alguns **anti-cheats de jogos** o
   tratam como suspeito, e no **Windows 11 com Integridade de Memória (HVCI) ligada ele é
   recusado de cara** — o driver está na blocklist de drivers vulneráveis da Microsoft.
2. **A zona térmica ACPI**, por WMI — nenhum driver envolvido, então o HVCI é irrelevante
   para ela. Precisa de administrador como qualquer consulta a `root\WMI`. A maioria dos
   notebooks publica uma zona; muitos desktops não publicam nenhuma. Ela mede onde a placa
   colocou um termistor, não o die, então espere um ou dois graus de diferença em relação a
   uma ferramenta dedicada.

   **Uma zona só é acreditada depois de ser vista mudando.** Publicar uma zona e medir
   alguma coisa são coisas diferentes: uma VM responde 0 °C fixo, e um notebook em que isto
   foi testado respondeu 95,1 °C fixo por 176 janelas seguidas enquanto a CPU oscilava entre
   7% e 30% — um trip point, não uma temperatura. Nada numa leitura isolada diz qual das
   duas você tem. Então essa fonte mostra `—` até o número se mexer pela primeira vez, e
   continua em `—` para sempre numa máquina cuja zona é decorativa.

Na prática:

| Sua situação | O que fazer |
|---|---|
| Rodando sem elevação | Rode como administrador. Muitas vezes é a correção inteira. |
| Elevado, Integridade de Memória **ligada**, notebook | A zona ACPI pode resolver. Dê um minuto — a primeira leitura é retida até o número se mexer. |
| Elevado, ainda `—` depois de alguns minutos | Sua máquina não tem zona térmica, ou tem uma que devolve constante. Desligar a Integridade de Memória (Segurança do Windows → Segurança do dispositivo → Isolamento de núcleo, e reiniciar) deixa o driver carregar. Isso é uma redução real na segurança da máquina — decisão sua, não uma recomendação. |

Para ver o que a sua máquina tem, num PowerShell elevado:

```powershell
Get-CimInstance -Namespace root/WMI -ClassName MSAcpi_ThermalZoneTemperature |
  ForEach-Object { "{0} => {1:N1} C" -f $_.InstanceName, ($_.CurrentTemperature/10 - 273.15) }
```

Um número significa que a fonte 2 funciona para você. `Not supported` significa que não.

### Iniciar elevado toda vez

O `startWithWindows` escreve em `HKCU\…\Run`, que não consegue elevar — isso é regra do
Windows, não escolha daqui. Para o widget iniciar elevado no logon sem um prompt de UAC toda
vez, use uma tarefa agendada:

```powershell
schtasks /create /tn VitalsCPU /sc onlogon /rl highest /tr "C:\caminho\para\VitalsCPU.exe" /f
```

## Histórico e o resumo diário

Dois arquivos, em `%LOCALAPPDATA%\VitalsCPU\logs\`.

**`samples-YYYY-MM-DD.jsonl`** — a camada crua. Um objeto JSON por janela de 15 segundos,
não por amostra, em cerca de 1,5 MB por dia. A primeira linha de cada arquivo é um cabeçalho
descrevendo a máquina, para que o arquivo se explique sozinho a quem o ler depois:

```json
{"h":1,"totalGb":31.8,"cores":12,"tz":"-03:00","app":"0.1.0","note":"cpu/mem in % of the whole machine; temp in C; cpuTop in %; memTop in GB; one record per rollup window"}
{"t":"2026-11-28T19:47:56-03:00","cpu":{"avg":26.7,"max":44.4},"mem":{"avg":94.1,"max":94.4,"usedGb":30.06},"temp":null,"cpuTop":[["node",8.7],["chrome",3.8]],"memTop":[["node",14.27],["chrome",5.58]]}
```

**`daily-YYYY-MM-DD.md`** — o ponto da coisa toda. Alguns KB de Markdown, escritos à
meia-noite para o dia que terminou, ou sob demanda. **Esse é o arquivo para colar num chat
com uma IA.** Ele é mantido deliberadamente abaixo de 4 KB para caber numa mensagem sem ser
truncado nem custar uma fortuna em tokens:

```markdown
# VitalsCPU — 2026-11-28

Units: cpu-s is core-seconds of CPU time (comparable to Task Manager); % is share of the whole machine; GB is GiB.
Machine: 12 cores, 31.8 GB RAM. Measured 0.8 min in 3 windows of 16.0 s.

CPU  avg 29.7%  p95 35.0%  max 63.1%
MEM  avg 95.1%  max 96.9%  peak 30.8 GB
TEMP unavailable

## Heaviest by CPU

| process | cpu-s | % | peak% | min |
|---|---|---|---|---|
| node | 67 | 11.6 | 17.6 | 0.8 |
| chrome | 27 | 4.8 | 6.7 | 0.8 |
```

A tabela de CPU ranqueia por **core-segundos consumidos**, não por percentual médio. Um
processo cravado em 100% por dois minutos ganha de um que ficou oscilando em 3% por oito
horas na pergunta "o que me custou mais", e uma média de amostras inverte isso. As duas
colunas estão lá.

Gere um na hora que quiser:

```powershell
VitalsCPU.exe --digest              # hoje
VitalsCPU.exe --digest 2026-11-27   # um dia específico
```

Arquivos mais velhos que `retentionDays` (30 por padrão) são apagados automaticamente.

## Configuração

Dois botões ficam no canto superior direito do overlay, apagados até você apontar para eles:
uma **engrenagem** que abre a janela de configurações (também **Configurações…** na bandeja)
e um **×** que fecha. Fechar é fechar de verdade, não esconder — esconder está na bandeja, e
o histórico do dia é gravado antes do processo morrer, então nada se perde de qualquer jeito.

![A janela de configurações](docs/images/settings.png)

As mudanças são aplicadas conforme você as faz — não existe botão OK, porque o overlay está
bem ali mostrando o resultado. As mesmas configurações vivem em
`%LOCALAPPDATA%\VitalsCPU\config.json`, que é relido cerca de um segundo depois de você
salvar, então dá para editar na mão também.

**É só arrastar.** Pegue em qualquer lugar e mova; ele se reancora no canto mais próximo de
onde caiu, então a posição sobrevive a uma troca de resolução ou a um monitor desconectado,
em vez de ser lembrada como coordenada crua que deixa de significar qualquer coisa. Arraste
para outro monitor e ele fica lá também.

### Click-through, e o preço dele

Os dois não podem ser verdade ao mesmo tempo. O Windows pergunta "esse pixel é sólido?"
*antes* de entregar um clique, então uma superfície que pode ser agarrada é uma superfície
que engole cliques — não existe repassar o clique depois do fato.

- **`clickThrough: false`** (o padrão) — um arraste simples move o widget de qualquer ponto.
  Cliques nele não chegam na janela de baixo.
- **`clickThrough: true`** — o widget fica invisível para o mouse, exatamente como um overlay
  deveria ser: clique direto através dele. Mover passa a ser arrastar pela **borda superior**
  (a faixa onde ficam os botões) ou **segurar Alt** e arrastar de qualquer lugar.

De um jeito ou de outro a engrenagem e o × continuam clicáveis, e até o espaço entre eles
segue a regra que você escolheu.

| Chave | Padrão | O que faz |
|---|---|---|
| `layout` | `"card"` | `"card"` ou `"strip"` |
| `scale` | `"normal"` | `"compact"`, `"normal"` ou `"large"` — 0,85× / 1× / 1,25× sobre o widget inteiro |
| `opacity` | `0.85` | 0,1–1,0; transparência real — em 1,0 é sólido, em 0,2 você lê a área de trabalho através dele |
| `monitor` | `0` | índice do monitor; volta para o primário se ele sumir |
| `corner` | `"topRight"` | `topLeft`, `top`, `topRight`, `bottomLeft`, `bottomRight` |
| `clickThrough` | `false` | true = cliques atravessam e você arrasta pela borda superior ou com Alt; false = arrasta de qualquer lugar |
| `offset` | `{x:16, y:16}` | pixels para dentro a partir do canto; arrastar o widget reescreve isso e o `corner` |
| `sampleIntervalMs` | `1000` | 250–5000 |
| `topCount` | `3` | 1–10 linhas por lista |
| `groupByName` | `true` | soma todos os processos do Chrome numa linha só |
| `smoothingAlpha` | `0.3` | 0,05–1,0; mais baixo significa uma lista mais calma e mais lenta |
| `modules` | tudo `true` | esconde CPU, memória ou temperatura individualmente |
| `thresholds` | `85 / 85 / 80` | onde um número fica âmbar |
| `logging` | ligado, 15 s, 30 dias | gravação, tamanho da janela, retenção |
| `startWithWindows` | `false` | escreve um valor em HKCU\…\Run |

O atalho do menu Iniciar **não** está nesta tabela de propósito: ele é um `.lnk` em disco,
então a existência do arquivo é a configuração. Fica em Settings e na bandeja, e o
config.json nunca fica sabendo dele.

Um config quebrado ou editado errado na mão cai para os padrões em vez de impedir o app de
abrir, e valores fora de faixa são limitados em vez de rejeitados.

Esconder o overlay pela bandeja **não** para a gravação. Uma tela limpa enquanto você
trabalha é exatamente quando você ainda quer o dia sendo medido. `logging.enabled` é o
interruptor.

## Quanto custa

Medido na máquina de desenvolvimento — uma caixa de 12 núcleos com 31,8 GB de RAM rodando
cerca de 410 processos — em build Release, com a inicialização excluída:

| | Medido | Orçamento |
|---|---|---|
| CPU, regime permanente | **0,2–0,3% da máquina** (cerca de 2,4% de um núcleo) | 0,5% |
| Working set | **57 MB depois do start, estabilizando perto de 82 MB** | 80 MB |
| Memória privada | **~90 MB** | — |
| Uma amostra completa | **~9 ms de mediana** | 15 ms |

Observações, porque número redondo esconde coisa:

- **A inicialização é a parte cara.** O primeiro minuto roda a cerca de 1,8% da máquina —
  JIT, parsing de XAML, a sondagem do driver de sensor. Depois assenta em um quinto disso.
  Cinco segundos depois de abrir, o app devolve as páginas de inicialização para o sistema,
  que é o que leva o working set de 160 MB para 57 MB; ele então sobe de volta para a casa
  dos 80 conforme as páginas que realmente precisa voltam. Numa janela de dez minutos ele
  não cresce depois disso.
- **Cerca de 6,5 ms de cada amostra é o `NtQuerySystemInformation` em si.** O kernel percorre
  todos os processos *e todas as threads* para montar essa tabela; nada do lado de quem chama
  muda isso, e uma máquina com menos processos paga proporcionalmente menos.
- **O número de 5 ms por amostra no documento de design era um chute feito antes de medir**,
  assim como os 80 MB. O orçamento por amostra foi re-derivado da medição em 15 ms. O número
  de memória cai exatamente em cima do orçamento, em vez de confortavelmente abaixo dele.

São medições de uma máquina, não promessas sobre a sua.

## Limitações conhecidas

- **Um jogo em fullscreen exclusivo cobre qualquer overlay.** É assim que o Windows funciona
  e nenhum overlay escapa disso. Modo borderless-windowed funciona normalmente.
- **Outra janela always-on-top pode acabar acima desta.** A gambiarra de sempre é um timer
  que fica reafirmando topmost; isso ficou de fora de propósito, em vez de queimar um
  wake-up a cada poucos segundos para brigar com um caso raro.
- **Memória por processo é working set**, que aparece um pouco mais alta que a coluna
  "memória privada" do Gerenciador de Tarefas.
- Só x64. Ainda não tem build ARM64.

## Testes

Não existe projeto de teste. O harness de asserções é compilado dentro do executável:

```powershell
./scripts/selfcheck.ps1           # ~195 checagens, sai com código ≠ 0 em falha
```

Ele cobre a aritmética de delta de CPU, a atribuição por processo e o agrupamento, a
suavização EMA, a seleção das duas fontes de temperatura, o rollup e a retenção de log, a agregação do resumo
incluindo o teto de 4 KB, o clamping do config, o posicionamento da janela e a área de
clique da engrenagem — além dos casos chatos: um config corrompido, um processo que morre
entre duas amostras, um PID reciclado, um driver de sensor recusado, uma linha JSONL
cortada no meio por queda de energia e um monitor que foi desconectado.

A checagem de custo de amostragem é afirmada em **microssegundos por processo**, não em
milissegundos por amostra. O custo é dominado pelo kernel percorrendo a tabela de processos,
então uma máquina com 500 processos paga inerentemente o dobro de uma com 250, e um
orçamento fixo em milissegundos na prática só registraria o quão ocupada estava a máquina do
autor naquele dia.

(O `selfcheck.ps1` existe porque o `VitalsCPU.exe --selfcheck` é um binário de subsistema
GUI: o shell não espera por ele nem captura sua saída. O script resolve isso.)

## Licença

MIT — veja [LICENSE](LICENSE).

As leituras de temperatura vêm do
[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor),
licenciado sob a **MPL-2.0** e usado aqui como dependência não modificada.

O ícone foi gerado com o modelo de imagem da OpenAI a partir do prompt guardado em
[`docs/icon/prompt.txt`](docs/icon/prompt.txt), e depois virou um `.ico` multi-tamanho pelo
[`scripts/make-icon.py`](scripts/make-icon.py) — que também é o único passo que deixa os
cantos transparentes.
