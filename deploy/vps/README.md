# StudioBook na VPS compartilhada

Este modelo pressupõe Linux (systemd), Nginx como proxy HTTPS, Node 22 LTS, runtime ASP.NET Core 10 e Supabase externo. **Não aplicar os modelos sem confirmar o proxy que já está em uso, o domínio exclusivo e a janela de implantação.** Se o servidor já usa Caddy, Traefik ou outro proxy, use a configuração equivalente dentro do proxy existente, não instale um segundo serviço nos mesmos sockets.

## Pré-checagem (só leitura)

1. Com o portfólio em execução, verifique `nproc`, `free -h`, `df -h /`, `uptime` e `ss -ltn`. Confirme memória livre em horário habitual, espaço suficiente para duas versões e se as portas 3080 e 5080 estão livres. Se houver conflito, escolha outras e ajuste todos os modelos e o build do Next.
2. Defina um domínio ou subdomínio exclusivo do StudioBook. Anote o domínio atual do portfólio, capture seu status HTTPS de referência e identifique como o proxy é recarregado. Não modifique o DNS, a pasta, as portas, os serviços ou o certificado do portfólio.
3. Confirme o acesso autorizado à VPS e ao gerenciador de segredos. Confirme o backup de produção e ensaie a restauração em outro banco. Não copie dados reais para o ambiente de desenvolvimento. Prepare ambiente e credenciais separados para testes.
4. Antes de abrir para clientes, defina o canal de suporte e o aviso de privacidade do produto. Garanta monitoramento externo do host HTTPS e teste a entrega de alerta. Proteja o acesso Master com uma camada de acesso privado ou multifator no proxy se disponível.

## Preparação

- Use um usuário de sistema separado `studiobook` e uma versão imutável em `/srv/studiobook/releases/<sha>`. Aponte `/srv/studiobook/current` para o SHA selecionado, guardando o SHA anterior para retorno. Não rode npm em produção como root. Evite compilar na VPS se a RAM estiver apertada.
- Compile para a arquitetura da VPS: `dotnet publish api -c Release -o <release>/api`. No artefato web, execute `npm ci` e `STUDIOBOOK_API_URL=http://127.0.0.1:5080 npm run build`; preserve `.next`, dependências de runtime, `public`, `package.json` e `next.config.ts` no diretório web. Se não conseguir transferir dependências para a mesma plataforma, instale com `npm ci` no alvo dentro da release, sem recompilar.
- Configure `/etc/studiobook/api.env` com acesso restrito (`root:root 0600`, lido pelo systemd). Aponte `ConnectionStrings__StudioBook` para o Supabase usando TLS com certificado validado. Configure `PlatformOwner__Email` e `PlatformOwner__PasswordHash` conforme o README do projeto. Não coloque senha, hash, chaves ou URL com credenciais no repositório nem em conversas.
- `StateDirectory=studiobook` preserva o anel de Data Protection sob a pasta de estado do usuário de serviço. Restrinja permissões e inclua a pasta em backup seguro. Não apague as chaves ao trocar de release. Se tiver mais de uma instância, compartilhe o anel de forma segura e configure controle de taxa no proxy.
- Aplique **apenas as migrações pendentes**: 006 do Master e 007 da conta, nessa ordem, se 001–005 já estão no banco. Verifique existência, dados e permissões antes/depois. **Não execute `db/demo.sql` em produção.** Se a base já tem as quatro empresas fictícias, preserve seus registros e pause-as pelo Master antes da apresentação a clientes, se não forem destinadas a uma demonstração pública.

## Publicação e retorno

1. Instale os dois serviços com nomes exclusivos e verifique unidades (`systemd-analyze verify`) e estado. API e web só escutam em loopback. Não exponha 3080/5080 no firewall. O encaminhamento do IP no modelo exige proxy local que substitui os cabeçalhos encaminhados.
2. Acrescente um arquivo Nginx exclusivo ao domínio do StudioBook. Valide com `nginx -t`. Emita o certificado somente para o novo domínio (webroot próprio, sem alterar o site existente), inclua o bloco HTTPS e valide novamente antes de recarregar. Não substitua o arquivo padrão nem edite o bloco do portfólio.
3. Confirme que portfólio e StudioBook seguem acessíveis por HTTPS, que o cookie da conta só é enviado com HTTPS e que API/Next pertencem à mesma release. Em estabelecimento de teste isolado, valide agendamento como visitante, conta opcional, favorito em outro dispositivo, histórico, login do salão e Master. Limpe ou pause o estabelecimento de teste sem atingir reservas reais.
4. Se a saúde de qualquer serviço piorar, desative só o novo vhost ou volte o link `current` para o par anterior e reinicie só as duas unidades do StudioBook. Não desligue o proxy compartilhado. O esquema 006/007 é aditivo: não remova tabelas para voltar a versão. Compare novamente o status HTTPS do portfólio e confirme a restauração.
