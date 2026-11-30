# VitalsCPU — overlay de sistema para Windows

**Data:** 2026-11-28
**Autor:** Danilo Rodrigues (danrrodrigues)
**Status:** design aprovado pendente

---

## 1. Intenção e o porquê

Um overlay permanente no Windows que mostra, em números, o quanto a máquina está
sendo consumida agora: CPU, memória, temperatura, e os 3 maiores consumidores de
CPU e de memória. Fica num canto da tela, com opacidade ajustável, e não interfere
em nada — clique atravessa, não rouba foco, não aparece no Alt+Tab.

Além do agora, ele **grava histórico em disco**. No fim do dia existe um resumo
pequeno, de poucos KB, que responde "o que consumiu meu dia" — e que foi
projetado para ser colado dentro de uma conversa com uma IA para análise. Esse é o
uso real do log: não é telemetria, não é gráfico bonito, é material de entrada
para análise feita fora do app.

Open source no GitHub pessoal, sob `danrrodrigues/VitalsCPU`.

Nome definido pelo autor: **VitalsCPU**. Namespace, nome do executável, pasta em
`%LOCALAPPDATA%` e nome do repositório seguem ele.

---

## 2. Objetivos

1. Ler CPU, memória, temperatura e top consumidores com custo próximo de zero.
2. Ficar visível e legível sobre qualquer papel de parede, sem atrapalhar nada.
3. Ser configurável no uso diário sem editar arquivo: layout, opacidade, canto,
   monitor, intervalo, quais módulos aparecem.
4. Gravar histórico e produzir um resumo diário pequeno o bastante para colar
   num chat e completo o bastante para a análise valer.
5. Ser leve de verdade e poder provar isso com números medidos.

## 3. Não-objetivos (v1)

GPU, disco, rede, janela de gráficos, interface de histórico, instalador,
auto-update, suporte a Linux/macOS, matar processo pelo widget, arm64,
tema claro/escuro automático do widget (ele é escuro translúcido em cima do
papel de parede — o acrílico já resolve o fundo).

## 4. Anti-objetivos

Coisas que fariam esse projeto falhar mesmo funcionando:

- **Pesar.** Nada de motor de browser, nada de runtime gordo residente. Se o
  widget aparecer no Gerenciador de Tarefas disputando com o que ele monitora,
  perdeu o sentido.
- **Exigir administrador para o básico.** CPU, memória e processos têm que
  funcionar sem privilégio nenhum. Só temperatura pode depender de admin.
- **Roubar foco, aparecer no Alt+Tab, ou piscar na frente do que você está
  fazendo.**
- **Log crescendo sem limite** no disco.
- **Resumo diário grande.** Se não couber confortavelmente numa conversa
  (teto prático: ~4 KB), ele não serve pro propósito.
- **Lista de processos dançando.** Se o top 3 reordena a cada segundo, ninguém
  consegue ler.

## 5. Restrições

- **Windows 10 1809+ e Windows 11, x64.** O acrílico e os cantos arredondados
  nativos são Windows 11; no Windows 10 cai para desfoque simples.
- **Temperatura de CPU não é exposta pelo Windows a programa comum.** A única via
  real é `LibreHardwareMonitorLib`, que carrega um driver em kernel mode
  (WinRing0). Consequências aceitas:
  - precisa rodar como administrador;
  - Windows 11 com Memory Integrity (HVCI) ativo pode recusar o driver;
  - alguns anti-cheat de jogo tratam esse driver como suspeito.
  Por isso temperatura é um módulo que **degrada para `—`** silenciosamente,
  nunca pede elevação, nunca derruba o app.
- **`LibreHardwareMonitorLib` é MPL-2.0.** O app é MIT. Usar como dependência é
  compatível; o README precisa declarar isso.
- **Jogo em tela cheia exclusiva cobre qualquer overlay.** Limite do Windows,
  vale para qualquer solução. Em janela sem borda funciona.
- .NET 10 SDK já instalado na máquina de desenvolvimento.

---

## 6. Abordagens consideradas

| | Abordagem | A favor | Contra |
|---|---|---|---|
| **A** | **C# + WPF (.NET 10), self-contained** | APIs de sensor do Windows são de primeira classe; `LibreHardwareMonitorLib` **é** biblioteca .NET (zero wrapper); XAML dá controle real de tipografia, acrílico e animação; SDK já instalado | ~50-70 MB de working set — não é o menor footprint possível |
| B | Rust + egui | O mais leve de verdade (~20 MB RAM, binário ~3 MB, zero runtime) | `sysinfo` **não lê temperatura de CPU no Windows**; seria FFI no WinRing0 na mão ou chamar o LHM por fora. egui é immediate-mode e o polimento tipográfico dá briga. Sem toolchain Rust na máquina |
| C | Tauri (UI em HTML/CSS) | Design premium sai de graça no CSS | WebView2 custa 80-120 MB de RAM num app ligado o dia inteiro, e os sensores exigem lado nativo em Rust de qualquer forma — paga B e C juntos |

Descartados antes de virarem alternativa: **Win32 + Direct2D puro** (trabalho
desproporcional ao ganho) e **WinUI 3** (deploy mais gordo e janela transparente
pior que WPF).

**Escolhido: A.** É o único stack onde as duas metades do problema são fáceis ao
mesmo tempo. O footprint maior é aceitável para um overlay e está dentro do
orçamento da seção 12.

---

## 7. O que aparece na tela

Duas apresentações dos **mesmos dados**, selecionáveis em `layout`. Referência
visual aprovada:
<https://claude.ai/code/artifact/0f705226-7194-4cba-b8c6-6d8291b4e52e>
(a direção "Instrumento" daquela página foi descartada).

### 7.1 `layout: "card"` — Vidro

Cartão com acrílico atrás, ~196 × 128 px em 100% DPI.

- Linha de cima: CPU, MEM, TEMP. Número grande e leve (Segoe UI Variable, peso
  300, `-0.03em` de tracking), rótulo minúsculo em Cascadia Mono com `0.15em`
  de tracking acima dele, unidade em corpo menor e opacidade reduzida ao lado.
- Sob cada número, um micrográfico dos últimos 60 segundos (polyline de 1 px,
  opacidade ~0.5).
- Hairline horizontal, e abaixo duas colunas: `TOPO CPU` e `TOPO MEM`, 3 linhas
  cada, nome à esquerda com elipse no overflow, valor à direita em monoespaçada
  tabular.

### 7.2 `layout: "strip"` — Faixa

Pílula de uma linha só, ~420 × 22 px em 100% DPI, pensada para encostar no topo.

- `23% CPU · 41% MEM · 78°C | chrome 14.2  Code 8.7  Discord 3.1`
- Valores em peso 600, unidades em corpo menor e opacidade reduzida, separador
  vertical hairline, nomes de processo em opacidade ~0.72 com o nome em negrito.
- Sem micrográfico — não cabe. Mostra só o topo de CPU; o topo de memória não
  entra nesse layout (fica no `card`).

### 7.3 Comum aos dois

- Todo dígito usa `tabular-nums` (em WPF: `Typography.NumeralAlignment="Tabular"`),
  senão o número tremula a cada atualização.
- **Acento é gasto num lugar só:** âmbar (`#E8A33D`) quando um valor cruza o
  limite configurado. Fora disso, tudo é neutro.
- Processos **agrupados por nome** por padrão: os 30 processos do Chrome somam
  num só. Nome é o da imagem sem `.exe`, comparado sem diferenciar maiúsculas.
  Sem isso a lista não serve pra nada.
- Temperatura indisponível mostra `—`, não `0` nem some.
- `topCount` vale para as duas listas no `card`, e para a única lista (CPU) no
  `strip`.
- O micrográfico é um anel de **60 amostras** em memória — não 60 segundos fixos.
  Com o intervalo padrão de 1 s dá no mesmo; com intervalo maior, ele cobre mais
  tempo. Nada disso é persistido: ao reiniciar, o gráfico começa vazio.

---

## 8. Como os dados são lidos

Tudo em um timer de `sampleIntervalMs` (padrão 1000 ms).

| Dado | Como | Custo |
|---|---|---|
| CPU total | `GetSystemTimes`, delta de idle/kernel/user entre amostras | 1 syscall |
| Memória | `GlobalMemoryStatusEx` → usado/total e percentual | 1 syscall |
| Processos | **`NtQuerySystemInformation(SystemProcessInformation)`**, uma chamada só, caminhando a lista por `NextEntryOffset` | 1 syscall, ~1-2 ms |
| Temperatura | `LibreHardwareMonitorLib`, em timer separado de 2 s | mais caro, por isso separado |

**Por que `NtQuerySystemInformation` e não `Process.GetProcesses()`:** uma
chamada devolve tempos de CPU e memória de todos os processos de uma vez, sem
abrir handle por processo, sem alocar centenas de objetos por segundo, e sem
lançar exceção nos processos protegidos que `Process.TotalProcessorTime` não
consegue ler. É a diferença entre caber no orçamento de performance e não caber.

Campos usados do `SYSTEM_PROCESS_INFORMATION`: `NextEntryOffset`, `ImageName`,
`UniqueProcessId`, `KernelTime`, `UserTime`, `WorkingSetSize`.

- **CPU por processo:** `delta(KernelTime + UserTime) / (elapsed100ns × núcleos lógicos) × 100`.
  Isso dá "% do total da máquina", igual à coluna do Gerenciador de Tarefas.
- **Memória por processo:** `WorkingSetSize`. Note que isso é working set, um
  pouco acima do "conjunto de trabalho privado" que o Gerenciador de Tarefas
  mostra na coluna Memória. Documentar no README em vez de tentar igualar.
- **Processo Idle é excluído.** Agrupamento é por nome de imagem sem extensão.
- **Suavização:** média móvel exponencial (α = 0.3) nos percentuais, e a
  ordenação acontece sobre o valor suavizado. É isso que impede a lista de
  dançar. **α é knob de calibração no config** — o valor certo só aparece
  olhando rodar.
- Se `NtQuerySystemInformation` falhar, registra o erro uma vez e a lista de topo
  fica vazia. Sem caminho alternativo: essa chamada é estável desde o NT 4 e um
  segundo caminho de código custaria mais do que protege.

**Temperatura:** `new Computer { IsCpuEnabled = true }`, `Open()`. Escolhe o
sensor uma vez, na ordem: nome contendo `Package` → `Tctl/Tdie` → maior entre
`Core #n`. Guarda a referência. `Open()` dentro de try/catch; se falhar ou não
houver sensor, a leitura é `null` para sempre e o motivo vai uma vez pro log.
Nunca eleva, nunca pergunta. O menu da bandeja detecta
`WindowsPrincipal.IsInRole(Administrator)` para explicar o `—` em vez de deixar
no escuro.

---

## 9. A janela

```
WindowStyle=None   AllowsTransparency=False   Topmost=True
ShowInTaskbar=False   ResizeMode=NoResize   SizeToContent=WidthAndHeight
```

**`AllowsTransparency=False` é deliberado e importante.** Com ele em `True`, WPF
usa janela *layered* e o acrílico nativo não compõe — você perde o efeito. Com
`False`:

- acrílico via `SetWindowCompositionAttribute` com `ACCENT_ENABLE_ACRYLICBLURBEHIND`;
- cantos arredondados via `DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND)`;
- e sai mais barato que a janela layered.

No Windows 10 cai para `ACCENT_ENABLE_BLURBEHIND`; em versão mais antiga, cor
translúcida chapada.

Depois de `SourceInitialized`, acrescenta ao estilo estendido via
`SetWindowLong(GWL_EXSTYLE)`:

- `WS_EX_TRANSPARENT` — clique atravessa;
- `WS_EX_NOACTIVATE` — nunca rouba foco;
- `WS_EX_TOOLWINDOW` — fora do Alt+Tab.

**Opacidade — cuidado, é contraintuitivo aqui.** Com `AllowsTransparency=False`,
`Window.Opacity` do WPF **não faz nada**: ele depende da janela layered que
acabamos de abrir mão. Quem implementar vai mexer no slider e não ver efeito
nenhum. O caminho correto tem duas pontas, e `opacity` do config alimenta as duas:

1. `Opacity` no elemento raiz do conteúdo (o `Grid` de dentro) — controla os
   números e as linhas;
2. o byte alfa da cor de tonalidade passada no `SetWindowCompositionAttribute`
   (`GradientColor`) — controla o quanto o vidro cobre o papel de parede.

Sem a ponta 2, baixar a opacidade deixa os números fantasmas sobre um vidro
opaco, o que fica pior que não ter opacidade. No `layout: "strip"` vale o mesmo.

**Posição:** canto escolhido (`topLeft`/`topRight`/`bottomLeft`/`bottomRight`/`top`)
+ `offset.x`/`offset.y` dentro da `WorkingArea` do monitor escolhido. Se o
monitor configurado não existir mais (desconectado), cai no primário sem
reclamar. **Sem arrastar na v1** — com clique atravessando, arrastar exigiria um
modo "destravado" e os offsets já cobrem o caso. Decisão minha.

**DPI:** `PerMonitorV2` no app.manifest, senão o widget borra ao mudar de
monitor com escala diferente.

**Conhecido, não resolvido preventivamente:** outra janela `Topmost` pode cobrir
o overlay. A correção usual é reafirmar `Topmost` num timer lento. Fica
documentado como problema conhecido; só entra código se acontecer de verdade.

---

## 10. Log e resumo diário

Em `%LOCALAPPDATA%\VitalsCPU\logs\`.

### 10.1 Camada crua — `samples-AAAA-MM-DD.jsonl`

A **primeira linha de cada arquivo** é um registro de cabeçalho, não uma amostra.
Ele existe por dois motivos: o resumo diário precisa do total de RAM e da
contagem de núcleos para converter percentual em GB e em CPU-segundos, e o
arquivo fica autoexplicativo para quem (ou o quê) o ler depois.

```json
{"h":1,"totalGb":31.9,"cores":16,"tz":"-03:00","app":"0.1.0","note":"cpu/mem em % do total da maquina; temp em C; cpuTop em %; memTop em GB"}
```

Depois dele, uma linha por janela de `rollupSeconds` (padrão 15 s), **não** por
amostra de tela. Append, flush a cada escrita (uma queda perde no máximo 15 s).

```json
{"t":"2026-11-28T14:03:15-03:00","cpu":{"avg":23.4,"max":61.2},"mem":{"avg":41.0,"max":42.1,"usedGb":13.4},"temp":{"avg":58,"max":71},"cpuTop":[["chrome",14.2],["Code",8.7],["Discord",3.1],["Docker",2.0],["explorer",1.1]],"memTop":[["chrome",4.2],["Code",1.8],["Docker",1.1],["explorer",0.2],["VitalsCPU",0.05]]}
```

`usedGb` é o **máximo** da janela, não a média — é o pico que interessa depois.
`t` é o início da janela, em hora local com offset; o dia do resumo é a data
local.

Chaves curtas de propósito: o destino final desse dado é um modelo que cobra por
token. Top **5** no log (a tela mostra 3) para o resumo ter material.
~5.700 linhas/dia, ~1,5 MB/dia.

Retenção: apaga `samples-*.jsonl` e `daily-*.md` mais velhos que
`retentionDays` (padrão 30), na inicialização e a cada virada de dia.

**Ocultar o widget pela bandeja não para a gravação.** Ocultar esconde a janela;
o histórico continua, que é justamente o que você quer num dia de trabalho com a
tela limpa. Quem desliga a gravação é `logging.enabled`. Isso também significa que
a "cobertura" do resumo mede o app rodando, não o widget visível.

### 10.2 Camada de resumo — `daily-AAAA-MM-DD.md`

Markdown, alvo de ~2-4 KB. Gerado **(a)** na primeira escrita após a meia-noite
local, referente ao dia que terminou, e **(b)** sob demanda pelo menu da bandeja
("Gerar resumo do dia"). É um agregado puro sobre o JSONL do dia.

Markdown e não JSON porque um modelo lê igualmente bem e **você** também lê, sem
ferramenta. A primeira linha declara as unidades, para o arquivo não depender de
prompt nenhum para ser interpretado.

Conteúdo:

1. **Cobertura** — quantos minutos foram realmente amostrados. O app não roda 24 h;
   sem isso qualquer média mente.
2. **Totais** — CPU média / p95 / máxima; memória média / máxima / pico em GB;
   temperatura média / máxima (ou "indisponível").
3. **Tabela: top 12 por CPU-segundos acumulados** — processo, cpu-s, % do total
   medido, pico %, minutos presente.
   *Por que CPU-segundos:* um processo a 100% por 2 minutos perde para um a 3%
   por 8 horas numa média de amostras, mas não no total. As duas colunas
   aparecem porque as duas perguntas são legítimas.
4. **Tabela: top 12 por memória** — pico GB, média GB.
5. **Os 5 maiores picos de CPU do dia** — hora, valor, e quem liderava naquele
   momento.

### 10.3 Log de erro

`%LOCALAPPDATA%\VitalsCPU\vitalscpu.log`, arquivo único com tamanho limitado. Falhas de
driver, de sensor e de escrita. Não é o log de métricas.

---

## 11. Configuração

`%LOCALAPPDATA%\VitalsCPU\config.json`, recarregado a quente por `FileSystemWatcher`
com debounce de 300 ms. O menu da bandeja escreve nesse mesmo arquivo.

```json
{
  "layout": "card",
  "opacity": 0.85,
  "monitor": 0,
  "corner": "topRight",
  "offset": { "x": 16, "y": 16 },
  "sampleIntervalMs": 1000,
  "topCount": 3,
  "groupByName": true,
  "smoothingAlpha": 0.3,
  "modules": { "cpu": true, "memory": true, "temperature": true },
  "thresholds": { "cpu": 85, "memory": 85, "temperature": 80 },
  "logging": { "enabled": true, "rollupSeconds": 15, "retentionDays": 30 },
  "startWithWindows": false
}
```

**Menu da bandeja** (`System.Windows.Forms.NotifyIcon` — já vem no framework
compartilhado, zero dependência): Mostrar/Ocultar · Layout (Cartão / Faixa) ·
Opacidade (25 / 50 / 75 / 100%) · Canto · Monitor · Intervalo · Módulos ·
Abrir config.json · Abrir pasta de logs · Gerar resumo do dia · Iniciar com o
Windows · Sair.

A bandeja é necessária, não enfeite: com clique atravessando o widget, não existe
onde clicar com o botão direito.

**Sem janela de configurações na v1.** Bandeja + config.json com recarga a quente
cobrem tudo que você pediu configurar. Uma tela de preferências é trabalho real e
entra depois, se incomodar. Decisão minha — se você quiser a tela já na v1, é
agora que muda.

**Iniciar com o Windows:** chave em `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
Sem tarefa agendada, sem admin.

**Instância única:** Mutex nomeado. Dois overlays empilhados seria o primeiro bug
reportado. O Mutex não se aplica a `--selfcheck`.

---

## 12. Orçamento de performance

Critérios de aceitação, verificáveis e publicados no README:

- Working set em repouso **≤ 80 MB**.
- CPU média **≤ 0,5%** em intervalo de 1 s, medida pelo próprio app ao longo de
  10 minutos.
- Uma amostra completa (sistema + processos) **≤ 5 ms**.

Se o acrílico custar GPU demais num caso real, `layout: "strip"` sem desfoque é
a saída já existente.

---

## 13. Estrutura e verificação

```
src/VitalsCPU/
  App.xaml(.cs)              instância única, bandeja, config, timers
  OverlayWindow.xaml(.cs)    janela transparente, troca de template
  Views/CardLayout.xaml      layout "card"
  Views/StripLayout.xaml     layout "strip"
  Metrics/SystemSampler.cs   GetSystemTimes + GlobalMemoryStatusEx
  Metrics/ProcessSampler.cs  NtQuerySystemInformation, deltas, grupo, EMA
  Metrics/TemperatureSensor.cs  LHM, nunca lança
  Logging/SampleLog.cs       JSONL, rotação, retenção
  Logging/DailyDigest.cs     agregação → Markdown
  Config.cs                  record + JSON + watcher
  Tray.cs                    NotifyIcon
  SelfCheck.cs               asserts
docs/superpowers/specs/      este documento
.github/workflows/build.yml
README.md  LICENSE
```

Um projeto só, `x64`, `win-x64` self-contained.

**Verificação: `VitalsCPU.exe --selfcheck`.** Roda asserts sobre as funções puras com
amostras sintéticas e sai com código 0 ou 1. Cobre o que pode silenciosamente
dar número errado:

- aritmética de delta de CPU (incluindo a primeira amostra, que não tem delta);
- percentual por processo somando coerentemente com o total;
- agrupamento por nome;
- suavização EMA;
- agregação do resumo diário (CPU-segundos, p95, cobertura) sobre um JSONL
  sintético de dia conhecido.

Sem framework de teste, sem fixture, sem projeto separado. Roda no CI numa linha.
**Detalhe de implementação:** o app é `WinExe`, então não tem console anexado —
`--selfcheck` precisa de `AttachConsole(ATTACH_PARENT_PROCESS)` para a saída
aparecer, senão imprime no vazio.

**CI:** um workflow, `dotnet publish -r win-x64 --self-contained` + `--selfcheck`
em push e PR; anexa o zip na release quando a tag casa com `v*.*.*` (semver,
primeira release `v0.1.0`). **Sem instalador na v1** — zip portátil.

**Idioma:** README, identificadores e comentários em inglês (é repositório
público, audiência internacional). Este documento de design fica em português.
Decisão minha.

---

## 14. Deixado para quem implementa

- Os valores exatos de tipografia e cor no XAML seguem o mockup aprovado da
  seção 7; ajuste fino é do implementador.
- Casamento de nome de sensor por fabricante de CPU (Intel/AMD variam) — a ordem
  da seção 8 é o começo, não a verdade final.
- Ícone da bandeja.
- `smoothingAlpha` e os limites de alerta são knobs: os padrões são chute
  informado e provavelmente mudam depois de ver rodando. O importante é que
  continuem configuráveis, não que o padrão esteja certo de primeira.
