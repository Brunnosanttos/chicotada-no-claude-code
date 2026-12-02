# Chicotada no Claude Code 🤠

Programinha para Windows: aperte **os dois botões do mouse ao mesmo tempo** e um chicote estala na tela, saindo da ponta do cursor, com um **CRACK!** bem alto.

Prefere o método tradicional? Troque a arma para a **havaiana de pau**. Ela treme de raiva ao som de **"AAAAAAAH... MULEQUE!"** e desce com um **PLAFT!** exatamente onde está o cursor.

E se o golpe acertar a caixa de texto do **Claude Code**, ele manda uma bronca e aperta Enter. 😄

- Chicote: **"TRABALHA MAIS RÁPIDO!!"**
- Havaiana de pau: **"AAAAH MULEQUE, VAI PROGRAMAR DIREITO!!"**

![Animação do chicote](docs/preview.png)

![Havaiana de pau](docs/havaiana.png)

## Como usar

1. Baixe o `Chicote.exe` na página de [Releases](../../releases) (ou compile, veja abaixo).
2. Abra o `Chicote.exe`. Ele fica no ícone perto do relógio.
3. Aperte os botões esquerdo e direito do mouse juntos.

Clique com o botão direito no ícone para:

- **Testar agora**
- escolher a **arma**: chicote ou havaiana de pau
- ligar/desligar o **som**
- ligar/desligar a bronca no Claude Code
- mudar o **tamanho** (pequeno, médio, grande)
- **iniciar com o Windows**
- **sair**

Não precisa instalar nada: usa o .NET Framework 4.8 que já vem no Windows 10/11.

## As armas

- **Chicote:** um laço rola pela trança até a ponta, que estala uns 350 px para o lado do cursor, com um **CRACK!**
- **Havaiana de pau:** a mão levanta a havaiana, que treme de raiva (💢) durante o "AAAAAAAH...". Ela desce no "MULEQUE!" bem em cima do cursor: estrela de gibi, **PLAFT!**, lascas de madeira e estrelinhas de tonto.

A escolha fica salva. O ícone perto do relógio muda conforme a arma.

## A bronca no Claude Code

No instante do golpe, o programa pergunta ao Windows (via UI Automation, a mesma acessibilidade usada por leitores de tela) o que está embaixo da ponta do chicote ou da sola da havaiana:

- **App Claude (desktop):** se o golpe pegar na caixa de prompt, ele foca nela, digita a bronca da arma e aperta Enter.
- **Claude Code no terminal** (Windows Terminal, PowerShell, cmd): funciona quando o título da janela contém "Claude".

Para acertar:

- **Chicote:** estale uns 350 px à esquerda da caixa de texto, na mesma altura. A ponta estala para a direita do cursor.
- **Havaiana:** é só apertar os dois botões em cima da caixa de texto.

Se não conseguir trazer a janela certa para a frente, ele **não digita nada**, para a frase nunca cair em outro programa.

## Compilar

Rode `build.bat`. Ele usa o compilador C# que já vem no Windows (`csc.exe` do .NET Framework 4) e gera o `Chicote.exe`. Se houver um `estalo.wav` ou um `muleque.wav` na pasta, eles vão embutidos no `.exe`.

## Trocar o som

Coloque o arquivo ao lado do `Chicote.exe` e reabra o programa (PCM 16 bits, mono ou estéreo):

- **`estalo.wav`** para o chicote. A estalada é alinhada automaticamente com o momento do estalo na animação.
- **`muleque.wav`** para a havaiana. Se o WAV tiver um marcador (*cue point*), a pancada acontece no marcador e a havaiana fica tremendo até lá. Sem marcador, a pancada vem logo de cara.

Sem nenhum desses arquivos, o programa usa sons sintetizados.

## Como funciona por dentro

- **Detecção do clique:** um gancho global de mouse (`WH_MOUSE_LL`) detecta um botão apertado enquanto o outro já está pressionado.
- **Animação:** o movimento é pré-calculado quadro a quadro e desenhado com GDI+ numa janela transparente "click-through" (`UpdateLayeredWindow`), por cima de tudo. O chicote é um laço que rola pela trança até a ponta, como num chicote de verdade. A havaiana segue o tempo do grito: levanta, treme, arma e desce.
- **Detecção do alvo:** acontece numa thread separada, durante a animação, então não atrasa nada.

## Limitações

- Se a janela em foco for de um programa aberto como administrador, o Windows não deixa o Chicote ver os cliques.
- Jogos em tela cheia exclusiva escondem a animação.
- O botão direito continua chegando ao programa embaixo do cursor, então menus de contexto podem abrir. O Chicote fecha o menu antes de digitar no Claude.

## Créditos

- Som do estalo: recortado e amplificado de "Efeito sonoro - Chicote (HD)", do canal *Top Efeitos Sonoros*.
- Grito "AAAAAAAH... MULEQUE!": recortado e amplificado de "Avaiana de Pau", do *Mundo Canibal* (vídeo "Avaiana de Pau Edição de 10 anos em FULL HD!", canal *Irmãos Piologo*).
- Código feito com a ajuda do [Claude Code](https://claude.com/claude-code).
