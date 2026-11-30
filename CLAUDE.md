# ScreenCord (app desktop)

Aplicativo desktop do ScreenCord: WPF (.NET 10, Windows x64). A API central fica no repositório `miguelsoeth/screencord.api`. O README tem a documentação funcional (recursos, configuração do Discord, execução local).

## Estrutura

- `src/ScreenCord`: o aplicativo.
- `src/ScreenCord.Contracts`: DTOs compartilhados com a API. **Existe uma cópia idêntica no repo da API**: ao mudar um DTO, atualize os dois repositórios e trate como mudança de contrato (ver versionamento).
- `tests/ScreenCord.Tests`: testes (Discord e API simulados; os de mídia usam o Media Foundation de verdade).
- `installer/ScreenCord.Installer`: instalador MSI (WiX), fora do `ScreenCord.sln`.
- `screencord.ps1`: painel de desenvolvimento (sobe API e app locais).
- `.github/workflows/`: `ci.yml`, `release.yml`.

## Comandos

```bash
dotnet build ScreenCord.sln
dotnet test ScreenCord.sln              # sempre rode antes de commitar
dotnet run --project src/ScreenCord     # Development: API local (http://localhost:5080)
```

## Fluxo de git

- Trunk-based: `main` sempre pronta para release.
- Trabalhe em branches curtas (`feat/...`, `fix/...`, `chore/...`) e integre na `main` por PR com squash merge. O `ci.yml` roda os testes (em `windows-latest`) em todo PR e push na `main`.
- A `main` é protegida pelo ruleset "main protegida" (Settings → Rules): **push direto é recusado** (inclusive para o dono do repo), só entra por PR com squash merge, o check `test` do CI precisa passar, e não pode haver force push nem exclusão da branch. Não é exigida aprovação de revisor. Fluxo: `git switch -c fix/x` → commit → `git push -u origin fix/x` → `gh pr create --fill` → `gh pr merge --squash --delete-branch` depois do CI verde. Se renomear o job `test` do `ci.yml`, atualize o ruleset, senão nenhum PR consegue ser mesclado.
- Mensagens no padrão Conventional Commits, em português: `feat: convites para grupos`, `fix: token expirado não renovava`, `chore: ...`, `docs: ...`, `refactor: ...`, `test: ...`. Mudança que exige uma versão nova da API: `feat!:` e explique no corpo.
- Nunca commite segredos. `appsettings.Local.json` é configuração local e não vai para a publicação.

## Versionamento (SemVer por tag)

- A versão vem da tag git `vMAJOR.MINOR.PATCH`. Não edite a versão no `.csproj` (lá fica `0.0.0-dev`, usada só no desenvolvimento). O CI passa `-p:Version=` com a versão da tag; ela aparece nas propriedades do exe (Detalhes → Versão do produto).
- **MAJOR**: mudança incompatível para quem usa o app (ex.: passa a exigir uma API nova que quebra versões antigas). Enquanto estiver em `0.x`, quebras sobem o MINOR.
- **MINOR**: funcionalidade nova.
- **PATCH**: correção.
- API primeiro, app depois. Se a versão nova do app depende de algo novo na API, lance a API antes; em quebra sem transição (caso 3 abaixo), lance o app logo em seguida, na mesma sessão. A API usa CalVer (`vAAAA.M.N`) e só o `minClientVersion` do `/health` é comparado com a versão do app; a versão da API nunca é lida como SemVer.

## Compatibilidade com a API e atualização automática

- Toda chamada à API (HTTP, hub SignalR e WebSocket de mídia) leva o cabeçalho `X-ScreenCord-Version` com a versão do build (`AppVersion.Current`; `ClientVersionContract` nos Contracts). A API recusa versões abaixo da sua `Clients:MinVersion` com **426** e código `client_outdated`. Builds de desenvolvimento (`0.0.0-dev`) são sempre aceitos.
- **Atualização automática** (`AppUpdater`; as perguntas e a decisão ficam no `UpdateFlow` e no `UpdatePolicy`): ao abrir, o app consulta `GET https://api.github.com/repos/miguelsoeth/screencord/releases/latest` e, ao mesmo tempo, o `minClientVersion` do `GET /health` da API (até 5 s; sem rede segue normalmente). A atualização é **opcional enquanto a API aceitar esta versão**: com "Atualizar automaticamente" ligado (padrão, `HKCU\Software\ScreenCord\AutoUpdate`, no menu da engrenagem) instala sem perguntar; desligado, pergunta "Atualizar agora / Agora não / Pular esta versão" (a pulada fica em `SkippedUpdate`; a pergunta volta numa versão maior). Abaixo do `minClientVersion` é **obrigatória**: "Atualizar / Sair", e se a instalação falhar o app aponta a página de download e fecha. O Sobre tem "Procurar atualizações", que ignora a versão pulada. Com o app aberto (ele fica dias na bandeja), `UpdateFlow.StartPeriodicChecks` repete a checagem a cada ~6 h (`UpdatePolicy.DecidePeriodic`): instala sozinho se o automático estiver ligado e exige a atualização se a API não aceitar mais a versão; a opcional não pergunta (fica para a abertura e o Sobre) e nada disso acontece durante uma transmissão (tenta na próxima). Ao instalar, baixa o `ScreenCord-Setup-<versão>-x64.msi` mostrando o progresso, fecha, um PowerShell oculto roda `msiexec /i ... /passive` e reabre o app. Só aceita o MSI com esse nome, do próprio repo, por HTTPS **e com a assinatura conferida** (`ReleaseSignature`): o release.yml assina cada MSI (ECDSA P-256) com a chave privada do secret `RELEASE_SIGNING_KEY` e anexa o `ScreenCord-Setup-<versão>-x64.msi.sig`; o app embute a chave pública (`ReleaseSignature.TrustedKeys`) e descarta o MSI que não confere (a mensagem assinada leva o nome, que tem a versão, e o SHA-256, então um MSI antigo não serve de versão nova). Release sem `.sig` não é oferecida. Isso protege contra quem roubar o `PUBLIC_RELEASES_TOKEN` ou a conta do repo público: ele não tem a chave. **Guarde a chave privada num cofre de senhas**: se ela se perder, as versões instaladas não aceitam mais nenhuma atualização assinada por outra chave; para trocar a chave sem quebrar a atualização, publique antes uma versão que embute as duas chaves em `TrustedKeys`. Build de desenvolvimento nunca se atualiza. Se o msiexec falhar, o app reabre com `--UpdateFailed=<versão>` e não tenta essa versão de novo na mesma execução; o log do msiexec fica em `%LOCALAPPDATA%\ScreenCord\logs`.
- A 0.2.0 e a 0.3.0 têm o script de instalação quebrado (msiexec recebia o caminho errado e o app reabria em loop) e só aceitam o nome antigo `ScreenCord-Setup-<versão>-win64.msi`. **Nunca volte a publicar o MSI com esse nome**: é ele que as faz entrar em loop. Quem está nelas instala a versão nova à mão uma vez.
- **Relatório de erros** (`ErrorReporter`): os logs Warning ou acima vão em lotes, a cada 30 s, para `POST /telemetry/errors` da API (painel em `/admin` na API), com a pilha e o trace W3C. O `CentralApiClient` manda `traceparent` em cada chamada e guarda o trace na `DiscordException` (`TraceId`); um log com o campo `{TraceId}` também o leva. Cada entrada leva também o estado do app (`ErrorContext`: tempo aberto, memória, compartilhamento ativo com encoder e resolução, em `share.*` para a tela e `camera.*` para a câmera, que ficam no ar juntas; transmissões assistidas) e as últimas 30 linhas do log de Information para cima (o rastro). Cada relatório leva o computador (`DeviceInfo`: placas de vídeo, driver, telas, processador, memória). Para algo aparecer no painel junto com os erros, ponha em `ErrorContext.Set` (e tire ao terminar). Nada de nomes de janela nem dados de conta ali, e a pasta do usuário vira `%USERPROFILE%`. Limites por execução: 5 repetições do mesmo erro e 500 entradas. Ligado por padrão (é o que dizem os termos do instalador, `License.rtf`), e a pessoa desliga em Configurações → Privacidade (`SettingsMenu`, engrenagem no cabeçalho e no login, que também tem o idioma e o "Sobre"), salvo em `HKCU\Software\ScreenCord\Telemetry` (`TelemetryPreference`); desligado, o `ErrorReporter` descarta a fila e o rastro e não manda nada. Ao mudar o que é enviado, atualize os termos (`License.rtf`), o texto do menu (`ErrorReportsHint`) e o README. Desligado de vez no Mockup e com `Telemetry:Enabled=false`. Logs nunca levam tokens: isso vale em dobro agora que eles saem do computador.
- Se a API responder 426 com o app aberto, a atualização vira obrigatória na hora (atualizar ou sair); sem versão nova publicada ainda, mostra o texto da API e o app segue (as salas locais funcionam).
- Como dá para recusar a atualização, subir `Clients:MinVersion` corta mais gente do que antes: só suba quando a versão mínima já estiver publicada há algum tempo.
- Por isso a release pública mais recente (`--latest` no `release.yml`) é o que todos os usuários recebem: nunca publique lá uma versão que não funcione com a API em produção.
- A v0.1.0 não tem o atualizador nem manda o cabeçalho (a API trata a falta dele como 0.1.0): quem está nela precisa instalar a próxima versão à mão uma vez.

### Mudanças de contrato

1. **Compatível (o normal):** a API ganha campos opcionais, endpoints ou métodos do hub novos e continua atendendo o formato antigo. O app ignora campos que não conhece. Lance a API, depois o app; nada de versão mínima.
2. **Quebra com transição (expandir e contrair):** a API passa a aceitar o formato novo e o antigo ao mesmo tempo (se precisar, ramifique pela versão com `HttpContext.GetClientVersion()` na API). Lance a API, depois o app (que usa o formato novo). Quando os usuários já tiverem se atualizado (por padrão o app se atualiza ao abrir, mas dá para desligar ou pular uma versão), suba `Clients:MinVersion` da API para a versão do app e remova o formato antigo numa release da API.
3. **Quebra sem transição possível:** numa release da API, faça a mudança e suba `Clients:MinVersion` para a versão do app que a acompanha; publique o app logo em seguida, na mesma sessão (deixe tudo pronto antes, para a janela ser mínima). Entre as duas releases, quem abrir o app vê o aviso de versão não aceita; depois da release do app, todos se atualizam sozinhos.

## Release

Para lançar uma versão, a partir da `main` atualizada e com os testes passando:

```bash
git tag v0.2.0
git push origin v0.2.0
```

O `release.yml` então:
1. roda os testes;
2. gera o instalador MSI (`dotnet build installer/ScreenCord.Installer -p:AppVersion=<versão>`, que publica o app como exe único autocontido com a versão da tag), assina com o secret `RELEASE_SIGNING_KEY` (para o release se a chave não for a embutida no app) e gera o `.msi.sig`;
3. envia o MSI ao VirusTotal (secret `VIRUSTOTAL_API_KEY`, chave da API pública gratuita; sem ela, ou com o VirusTotal fora do ar, segue sem enviar);
4. cria a GitHub Release com notas geradas a partir dos commits e o `ScreenCord-Setup-<versão>-x64.msi` anexado, e acrescenta no fim das notas a seção "Verificar o instalador" (SHA-256 e link da análise no VirusTotal);
5. cria a mesma release (mesmas notas e MSI) no repo público `miguelsoeth/screencord`, usando o secret `PUBLIC_RELEASES_TOKEN` (fine-grained PAT com `Contents: read and write` só nesse repo).

Um MSI de versão maior substitui a instalação anterior (mesmo `UpgradeCode`), preservando a sessão do Discord.

O download público e a atualização automática vêm do `miguelsoeth/screencord`: ele guarda só a landing page (`index.html`, no GitHub Pages em https://screencord.miguelsoeth.online/) e as releases. A página lista as releases desse repo pela API do GitHub e aponta o botão para o MSI da mais recente. Não crie releases lá à mão.

Não crie tags para testar o pipeline: cada tag gera uma release pública, que todos os usuários recebem pela atualização automática. Para refazer uma release com falha, apague a release e a tag nos dois repos (`gh release delete v0.2.0 --cleanup-tag`, e o mesmo com `--repo miguelsoeth/screencord` se ela chegou a ser criada lá) e crie a tag de novo.

O instalador é distribuído só pelas GitHub Releases (o VPS não serve mais downloads).

### Versões depreciadas e com defeito

Versões antigas não são apagadas: são arquivadas com `release-status.ps1`, que edita a release nos dois repos.

```powershell
.\release-status.ps1 v0.1.0 deprecated "Não tem a atualização automática e o servidor não aceita mais esta versão."
.\release-status.ps1 v0.7.0 broken "O compartilhamento fecha sozinho. Use a v0.7.1."
.\release-status.ps1 v0.7.0 ok   # tira a marca
```

- `deprecated`: não funciona mais (ex.: abaixo do `Clients:MinVersion` da API). `broken`: defeito grave (ex.: a 0.2.0 e a 0.3.0, que entram em loop ao se atualizar).
- O script põe no começo das notas um comentário `<!-- screencord:status ... -->` com o motivo (lido pela landing page) e um aviso visível no GitHub, e muda o título para `vX.Y.Z (depreciada)` ou `(com defeito, não instale)`. Rodar de novo substitui a marca.
- A landing page tira as versões marcadas da lista principal, mostra-as recolhidas em "Versões arquivadas" com o motivo e pede confirmação antes do download. O botão de download nunca aponta para uma versão marcada.
- A marca não muda a release "latest" do GitHub, que é o que a atualização automática baixa. Se a mais recente estiver com defeito, a saída é lançar logo uma correção (PATCH).

## Idiomas

- O app tem português, inglês e espanhol. Todo texto da interface fica em `src/ScreenCord/Localization/Strings.cs`, com as três traduções lado a lado (`T("pt", "en", "es")`). No XAML: `{l:Tr Chave}` (ou `{l:Tr ChaveFormat, Path=Nome}` para textos com `{0}`); no C#: `Strings.Chave`. Nada de texto fixo nas telas. Logs ficam em português.
- A troca é ao vivo (engrenagem de configurações no cabeçalho e no login): o `{l:Tr}` se atualiza sozinho e todo `ObservableObject` avisa a interface. Texto montado em code-behind precisa ouvir `Loc.LanguageChanged`.
- A escolha fica em `HKCU\Software\ScreenCord\Language` (`pt`, `en`, `es`). O instalador mostra a tela "Idioma" na primeira instalação, grava o mesmo valor e o lê de volta nas atualizações (inclusive a automática). Sem valor, vale o idioma do Windows (senão, inglês).
- Os testes rodam em português (o padrão do `Loc`). Testes que trocam o idioma ficam na coleção `LanguageCollection`, que não roda em paralelo; o `LocalizationTests` confere que toda chave do XAML existe e que as três línguas têm os mesmos `{0}`.

## Contas

- Três jeitos de entrar: Discord (OAuth2; o token do Discord é trocado por uma sessão da API a cada abertura), **conta com e-mail** (sem Discord, na API) e "Usar sem conta" (só salas locais, sem API).
- Conta com e-mail: `EmailAccountService` + `MainViewModel.Email.cs` (passos `EmailStep`: entrar, criar conta, código de confirmação, recuperação). Rotas `/auth/email/*` da API; recusas chegam como `DiscordException` `Rejected` com o `ErrorCode` da API, e a tela traduz pelo código (o texto da API é só em português). O token da API fica salvo com DPAPI (`IEmailSessionStore`, `email-session.dat`), porque sem a senha não há como entrar de novo; um 401 apaga a sessão salva. Senha, código e token nunca vão para log.
- Nos DTOs, `Kind` diz o tipo da conta (`AccountKind`, ausente = Discord) e a conta com e-mail vem com `DiscordId` "0" (foto padrão); versões antigas do app a mostram como uma conta do Discord sem foto.
- Ao mudar o que a conta com e-mail guarda ou envia, atualize os termos (`License.rtf`) e o README.

## Salas locais

- Ficam em `src/ScreenCord/Local`: funcionam sem a API (e sem conta do Discord, no "Usar sem conta"). A tela de grupos usa o `RoutedGroupsRealtime`, que manda entrar, sair e anunciar compartilhamento para a API ou para a sala local conforme o grupo; os amigos usam só a conexão da API (`ApiRealtime`).
- Portas fixas TCP 47830 e UDP 47831 (`LocalNetwork`): a regra do firewall depende delas. Não mude sem atualizar a regra (`FirewallRule`) e o README.
- O servidor das salas é um `TcpListener` com WebSocket próprio (`LocalServer`), de propósito: o `HttpListener` exigiria administrador para escutar fora do localhost.
- O protocolo da sala tem versão (`LocalMessage.CurrentProtocol`, hoje 3: token e id da sala no pedido de conexão). Mudança incompatível no formato (inclusive no handshake): suba a versão (salas de versões diferentes recusam a entrada com aviso para atualizar).
- Convite pela internet (`RoomInvite`): link `screencord://join?v=1&...` com endereços (IP público por STUN, `StunClient`, e os da rede), impressão digital, token e nome. O formato tem versão própria (`RoomInvite.FormatVersion`); mudou o formato, suba. O link é dado não confiável: valide tudo em `RoomInvite.Parse` e confirme antes de conectar.
- Token da sala (`LocalRoomHost.Token`, 256 bits, `RenewToken` revoga): exigido de quem conecta de fora de `LocalNetwork.IsLocal` e comparado em tempo constante; LAN e VPNs entram sem ele. Tokens e links nunca vão para log nem para o `ErrorReporter`. O `LocalServer` tem limites antes da autenticação (tempo, cabeçalhos, conexões esperando) e o `ConnectionGuard` (bloqueio por endereço depois de recusas por token ou chave).
- Endereços da sala e do convite: `LocalNetwork.RoomAddresses()`, que deixa de fora os adaptadores virtuais da rede de casa (sem gateway: Hyper-V, WSL, VirtualBox).
- Firewall: as regras padrão só liberam as faixas privadas (`LocalNetwork.Ranges`). A regra para qualquer endereço ("convidados de fora da rede", TCP 47830) só nasce do interruptor "Aceitar convidados de fora da rede" da sala (`--configure-firewall --allow-internet`; `--local-only` apaga) e nunca é o padrão; o `--remove-firewall` apaga as três.
- Protocolo `screencord://`: registrado pelo instalador (`HKCU\Software\Classes\screencord`) e, fora do MSI, ao abrir (`UrlProtocol`). Aberto por um link, o app ignora os outros argumentos. A segunda instância repassa o link à primeira por um pipe nomeado só do usuário (`SingleInstance`); antes do login, o `MainViewModel` guarda o convite.
- Qualidade: pelo servidor valem os limites que a API informa em `GET /limits` (`StreamLimits.Relay` é só o padrão e o que vale sem resposta); quem administra a API ajusta no painel `/admin`, sem lançar versão. Eles têm `Profiles` (combinações de resolução e fps; uma maior cobre as menores) e um teto de taxa de bits; nas salas locais, `StreamLimits.Direct`. Não deduza "direto" dos números (o servidor pode liberar tanto quanto a sala local): o `SharePickerViewModel` compara com a instância `StreamLimits.Direct`.

## Cuidados

- O app recusa `http` fora de localhost para a API; a URL de produção é `https://api.screencord.miguelsoeth.online`. As salas locais usam `wss://` direto entre os computadores da rede, com certificado autoassinado por execução (`LocalCertificate`) conferido pela impressão digital que vem no anúncio da sala e em cada compartilhamento.
- O instalador é por usuário (sem administrador). A regra do firewall é a única coisa que pede administrador: o próprio exe com `--configure-firewall`, chamado pelo instalador na primeira instalação e pelo botão "Liberar no firewall".
- O `UpgradeCode` em `installer/ScreenCord.Installer/Package.wxs` nunca muda.

## Licença

- O app é GPL-3.0 (`LICENSE`); a API é AGPL-3.0. O nome e a marca ScreenCord ficam fora da licença.
- Toda dependência nova que vai no exe precisa ter licença compatível com a GPL-3.0 (MIT, BSD, Apache-2.0 servem; nada de licença proprietária ou "só uso não comercial") e entrar no `THIRD-PARTY-NOTICES.txt`, que o instalador leva junto com o `LICENSE`.
- O WiX 6 vem com o EULA de taxa de manutenção (OSMF), que só vale para quem tem receita com o software. Hoje o app é gratuito (apoio voluntário no Ko-fi); se isso mudar, reveja.
