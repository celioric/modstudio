# Assinatura de código do ModStudio

O `.exe` portátil é assinado pela [SignPath Foundation](https://signpath.org), que dá certificado
de assinatura de código de graça para projetos de código aberto. O build e a assinatura rodam no
GitHub Actions ([`.github/workflows/release.yml`](../../.github/workflows/release.yml)):

1. Runner Windows do GitHub: testes e `build-portatil.ps1 -Etapa exe`.
2. O `.exe` vai para a SignPath, que espera a aprovação manual de um aprovador e devolve o `.exe`
   assinado.
3. O workflow confere a assinatura, monta o `.zip` (`-Etapa zip`) e, quando foi disparado por uma
   tag `v<versão>`, cria a release em **rascunho** com o `.zip`. Publicar a release é manual.

Sem o segredo `SIGNPATH_API_TOKEN`, a assinatura é pulada e o `.zip` sai sem assinatura, só como
artefato da execução.

## Configuração (uma vez)

### Na SignPath (depois da aprovação do projeto pela SignPath Foundation)

1. Em *Trusted Build Systems*, adicionar **GitHub.com** e ligá-lo ao projeto `modstudio`.
2. Instalar o app da SignPath no GitHub com acesso a `celioric/modstudio`.
3. Em *Artifact Configurations* do projeto, colar [`artifact-configuration.xml`](artifact-configuration.xml)
   e deixá-la como padrão.
4. Conferir o slug da política de assinatura (normalmente `release-signing`) e incluir a conta
   como aprovador.
5. Criar um usuário de CI (*Users › Add CI user*), dar a ele permissão de *submitter* na política
   e gerar o token de API.

### No GitHub (Settings › Secrets and variables › Actions)

| Tipo | Nome | Valor |
| --- | --- | --- |
| Secret | `SIGNPATH_API_TOKEN` | token do usuário de CI da SignPath |
| Variable | `SIGNPATH_ORGANIZATION_ID` | ID da organização na SignPath |
| Variable | `SIGNPATH_PROJECT_SLUG` | só se o slug do projeto não for `modstudio` |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | só se o slug da política não for `release-signing` |

## Gerar uma versão assinada

1. Subir o `<Version>` no `Directory.Build.props` e fazer o commit.
2. Criar e enviar a tag: `git tag v0.9.7` e `git push origin v0.9.7`.
3. Aprovar o pedido de assinatura na SignPath (chega por e-mail; o workflow espera até 1 hora).
4. Conferir e publicar a release em rascunho no GitHub.

O SmartScreen pode ainda mostrar o aviso nos primeiros downloads de um certificado novo: a
reputação no Windows é atrelada ao certificado e cresce com os downloads.
