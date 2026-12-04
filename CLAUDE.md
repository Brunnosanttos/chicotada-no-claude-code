# Chicote: notas para o Claude Code

O Chicote é um programinha de bandeja para Windows. Quando os dois botões do mouse são apertados juntos, ele anima um golpe na tela: chicote ou havaiana de pau. Se o golpe acertar a caixa de prompt do Claude Code, ele digita uma bronca e aperta Enter. Detalhes para o usuário estão no [README.md](README.md).

## Código e build

- Todo o programa está em `Chicote.cs`.
- Compila com o `csc.exe` do .NET Framework 4.x, que **só aceita C# 5**. Nada de `$"..."`, `?.`, `nameof`, `=>` em membros, tuplas etc.
- Para compilar, rode `build.bat`. Ele gera o `Chicote.exe`, que fica fora do git, e embute `estalo.wav`, `muleque.wav` e `chicote.ico`.
  - No PowerShell: `cmd.exe /c "<caminho>\build.bat" < nul`
- Textos da interface, mensagens de commit e notas de Release são em **português**.
- As configurações do usuário ficam em `HKCU\Software\ChicoteMouse` (Arma, Som, Tamanho, Provocar, AvisarAtualizacao).
- Opções de linha de comando para teste, sem abrir a bandeja. A arma vai no fim, como `havaiana`; sem nada, usa o chicote.
  - `--render <pasta> [havaiana]`: quadros da animação, folha de contatos e o WAV final
  - `--selftest <pasta> [havaiana]`: dispara na tela e tira fotos
  - `--typetest <saida.txt> [havaiana]`: testa a digitação da bronca numa janela de teste
  - `--probe <x> <y> <saida.txt> [havaiana]`: diz o que o golpe acertaria naquele ponto
  - `--update-test <github|url> <saida.txt> [install]`: procura atualização; com `install`, também troca o exe e reabre
  - `--poke-sim <saida.txt> <atraso_ms> [chord|left|right|drop]`: roda a entrega da bronca (`ClaudePoke.Deliver`) no campo do app do Claude **sem apertar Enter**
    - registra o texto do campo ao longo do tempo e apaga no fim;
    - só roda com o campo vazio;
    - `chord`/`left`/`right` clicam antes em cima do campo;
    - `drop` finge que a 1ª digitação perdeu o começo, para testar a redigitação;
    - feche o Chicote que estiver rodando antes, ou desligue a bronca dele (`Provocar`=0), senão ele reage aos cliques simulados.

## A bronca no app do Claude (`ClaudePoke` em `Chicote.cs`)

O clique direito do gesto abre o menu de contexto do app do Claude (Desfazer/Refazer/Recortar/Copiar/Colar/Selecionar tudo). Esse menu é uma janela própria do Chromium (`Chrome_WidgetWin_1`, sempre no topo, de ferramenta e sem foco), não um menu `#32768` do Windows. Enquanto ele está aberto, engole as teclas: a frase chegava como "AI PROGRAMAR DIREITO!!". Por isso há três camadas:

1. **No gancho do mouse (`MouseHook`):** quando o esquerdo já está apertado, o direito do gesto é engolido (descer e subir). Se o direito veio primeiro, ele já passou e o "subir" **não** é engolido, porque isso deixaria o botão preso no Windows.
2. **`CloseAppMenu`:** se esse menu estiver aberto, aperta Esc antes de digitar.
   - Só no app do Claude, nunca no terminal.
   - Só com o menu confirmado, porque no Claude o Esc também interrompe a resposta.
3. **`Deliver`:** com o campo vazio antes, lê o texto do campo (UI Automation, `ValuePattern`) e só aperta Enter com a frase inteira. Se veio cortada, faz Ctrl+A e redigita.

## Lançar uma atualização (Release)

Quem tem a v1.2 ou mais nova se atualiza sozinho pela Release **Latest** deste repositório: o programa confere 20 s depois de abrir e depois a cada 6 h. Para lançar, por exemplo, a v1.3:

1. **Aumente a versão** em `Chicote.cs`: `AppInfo.Version = "1.3"`. Essa versão vai gravada no exe, e o atualizador recusa um exe com versão menor que a da tag.
2. **Compile** com `build.bat` e confira com `(Get-Item Chicote.exe).VersionInfo.FileVersion`, que deve dar `1.3`.
3. **Commite e dê push** no `main` com a conta pessoal (veja "Contas do GitHub" abaixo).
4. **Crie a Release** com a tag `v` + versão e o exe anexado com o nome exato `Chicote.exe`:

   ```powershell
   $env:GH_TOKEN = (gh auth token --hostname github.com --user Brunnosanttos)
   gh release create v1.3 Chicote.exe --repo Brunnosanttos/chicotada-no-claude-code --target (git rev-parse HEAD) --title "Chicote v1.3: <resumo>" --notes-file <notas.md> --latest
   ```

   - O `--target` precisa do **SHA completo**. Com o SHA curto, o GitHub responde HTTP 422.
   - Escreva as notas em português, no mesmo formato das Releases anteriores, e mantenha o aviso do SmartScreen (o exe não é assinado).
5. **Confira**:
   - `Chicote.exe --update-test github saida.txt` com o exe novo deve responder "em dia".
   - Opcional: compile uma cópia com uma versão menor (ex.: `1.2.9`) numa pasta temporária e rode `--update-test github saida.txt install` nela. Ela deve baixar a Release nova, conferir o SHA-256 e se trocar.
6. **Atualize a cópia instalada do dono**, em `C:\Users\user\Documents\Chicote\Chicote.exe`: feche o processo `Chicote`, copie o exe novo e abra de novo. Ou deixe o próprio atualizador fazer isso.
   - O exe que está rodando não pode ser sobrescrito, por isso é preciso fechar o processo antes de copiar.

O atualizador fica em `Updater`, dentro de `Chicote.cs`. Antes de trocar o exe, ele confere três coisas:

- o download vem de `https://github.com/Brunnosanttos/chicotada-no-claude-code/releases/download/`;
- o SHA-256 bate com o campo `digest` da API;
- `AssemblyName.GetAssemblyName(exe).Version` é maior ou igual à versão da tag.

Para testar sem publicar, rode `--update-test http://127.0.0.1:<porta>/latest.json saida.txt install` com um servidor local que imite a resposta de `/releases/latest`. Nesse modo, ele só aceita download de localhost.

## Contas do GitHub (importante)

- O repositório é da conta **pessoal**: `Brunnosanttos/chicotada-no-claude-code`.
- Nesta máquina o `gh` tem mais de uma conta logada, e a conta ativa pode ser a da empresa. Para este repositório:
  - **nunca** use a conta ativa;
  - **nunca** troque a conta ativa (`gh auth switch`);
  - passe o token da Brunnosanttos só no comando, via `GH_TOKEN`, como no passo 4.
- O clone original já tem a config local do git certa:
  - `user.name` = `Brunnosanttos`
  - `user.email` = `106104462+Brunnosanttos@users.noreply.github.com`
  - um credential helper que pega o token da Brunnosanttos

  Num clone novo, configure assim antes de commitar, para nunca usar o e-mail da empresa.
- Commit, push e Release só quando o dono pedir.

## Segunda cópia aberta (`Takeover` em `Chicote.cs`)

O Chicote roda uma instância só (mutex `Local\ChicoteMouse_SingleInstance`). Quando outra cópia é aberta:

- **A cópia aberta é mais nova** que a que está rodando: ela fecha a antiga e assume.
  - Para identificar, procura um processo com "chicote" no nome e lê a versão do exe: `ProductName` = `AppInfo.Product`. As v1.0/v1.1 não têm versão e são reconhecidas pelo `OriginalFilename` = `Chicote.exe`.
  - Primeiro sinaliza o evento `Local\ChicoteMouse_Exit_<pid>`, que as v1.3+ escutam para fechar direito.
  - Se não houver evento (v1.2 ou mais velha) ou a antiga não fechar em 5 s, encerra o processo à força. Depois pega o mutex.
- **A cópia aberta é igual ou mais velha**: só mostra o aviso de que já está rodando.

Não renomeie o evento nem o mutex, e mantenha `AppInfo.Product`: as versões publicadas dependem deles para se reconhecerem.

## Cuidados

- **Uma instância só.** Para testar algo que abre o app, como `--update-test ... install`, feche o Chicote que estiver rodando antes e abra de novo depois. Abrir um build mais novo por cima já fecha o antigo sozinho.
- **`Start-Process -Wait` trava** quando o app se reabre, porque espera os processos filhos. Use `Start-Process -PassThru` e depois `Wait-Process -Id`.
- **Não ligue "Iniciar com o Windows"** na máquina do dono sem ele pedir.
- **Sons de terceiros** têm crédito na seção "Créditos" do README. Mantenha os créditos ao trocar ou adicionar sons.
