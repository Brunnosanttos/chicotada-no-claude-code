# Chicotada no Claude Code 🤠

Programinha para Windows: aperte **os dois botões do mouse ao mesmo tempo** e um chicote estala na tela, saindo da ponta do cursor, com um **CRACK!** bem alto.

E se a ponta do chicote acertar a caixa de texto do **Claude Code**, ele digita **"TRABALHA MAIS RÁPIDO!!"** e aperta Enter. 😄

![Animação do chicote](docs/preview.png)

## Como usar

1. Baixe o `Chicote.exe` na página de [Releases](../../releases) (ou compile, veja abaixo).
2. Abra o `Chicote.exe`. Ele fica no ícone perto do relógio.
3. Aperte os botões esquerdo e direito do mouse juntos.

Clique com o botão direito no ícone para:

- **Estalar agora (teste)**
- ligar/desligar o **som do estalo**
- ligar/desligar a bronca no Claude Code (**"TRABALHA MAIS RÁPIDO!!"**)
- mudar o **tamanho** (pequeno, médio, grande)
- **iniciar com o Windows**
- **sair**

Não precisa instalar nada: usa o .NET Framework 4.8 que já vem no Windows 10/11.

## A bronca no Claude Code

No instante do estalo, o programa pergunta ao Windows (via UI Automation, a mesma acessibilidade usada por leitores de tela) o que está embaixo da ponta do chicote:

- **App Claude (desktop):** se a ponta passar sobre a caixa de prompt, ele foca nela, digita a frase e aperta Enter.
- **Claude Code no terminal** (Windows Terminal, PowerShell, cmd): funciona quando o título da janela contém "Claude".

Para acertar, estale uns 350 px à esquerda da caixa de texto, na mesma altura: a ponta estala para a direita do cursor.

Se não conseguir trazer a janela certa para a frente, ele **não digita nada**, para a frase nunca cair em outro programa.

## Compilar

Rode `build.bat`. Ele usa o compilador C# que já vem no Windows (`csc.exe` do .NET Framework 4) e gera o `Chicote.exe`. Se houver um `estalo.wav` na pasta, ele vai embutido no `.exe`.

## Trocar o som

Coloque um `estalo.wav` (PCM 16 bits, mono ou estéreo) ao lado do `Chicote.exe` e reabra o programa. A estalada é alinhada automaticamente com o momento do estalo na animação. Sem nenhum `estalo.wav`, o programa usa um som sintetizado.

## Como funciona por dentro

- **Detecção do clique:** um gancho global de mouse (`WH_MOUSE_LL`) detecta um botão apertado enquanto o outro já está pressionado.
- **Animação:** o movimento é pré-calculado: um laço que rola pela trança até a ponta, como num chicote de verdade. Ela é desenhada com GDI+ numa janela transparente "click-through" (`UpdateLayeredWindow`), por cima de tudo.
- **Detecção do alvo:** acontece numa thread separada, durante a animação, então não atrasa nada.

## Limitações

- Se a janela em foco for de um programa aberto como administrador, o Windows não deixa o Chicote ver os cliques.
- Jogos em tela cheia exclusiva escondem a animação.
- O botão direito continua chegando ao programa embaixo do cursor, então menus de contexto podem abrir. O Chicote fecha o menu antes de digitar no Claude.

## Créditos

- Som do estalo: recortado e amplificado de "Efeito sonoro - Chicote (HD)", do canal *Top Efeitos Sonoros*.
- Código feito com a ajuda do [Claude Code](https://claude.com/claude-code).
