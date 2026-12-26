# TELAR — instruções para o Claude

Joga no PC da TV usando a força do PC da sala: o **PC Forte** roda o jogo e transmite tela e som; o **PC da TV** mostra e manda teclado,
mouse e controle. Fora de casa, pelo Tailscale (rede privada entre PCs pela internet), serve de acesso remoto. Só para Windows.
Quem cuida: Justino. Ele está aprendendo a programar: fale em português simples, explique o termo técnico quando usar e o que cada
comando faz antes de rodar.

**Este repositório é PÚBLICO**, e o site sai dele (GitHub Pages). Tudo o que entrar aqui, inclusive este arquivo, qualquer pessoa lê.

## Onde fica o trabalho

- **A pasta principal é a do PC do Justino.** Este repositório recebe dela o que o `fonte\publicar.ps1` copia. A pasta `motores\`
  (Sunshine, Moonlight, ViGEmBus e o driver de tela virtual) e a chave privada **não estão aqui**: não dá para gerar o TELAR só com o repositório.
- **Cuidado:** o `publicar.ps1` copia os arquivos do PC por cima dos daqui, sem comparar. Código mudado só no GitHub (pelo celular, por
  exemplo) **se perde na próxima publicação** se antes não for levado para a pasta do PC. Avise o Justino sempre que mudar código por aqui.
- `justinocosta007/PROGRAMA-TELAR` é outro repositório e estava vazio em 26/12/2026.

## Regras que nunca podem ser quebradas

1. **Push no `main` e `publicar.ps1` só com autorização expressa do Justino.** O `main` é o que os TELARs instalados procuram para se
   atualizar. Trabalhe em outro ramo.
2. **A chave privada de publicação nunca sai do PC do Justino** (`%LOCALAPPDATA%\TELAR-publicacao\chave-privada.xml`). Não pedir, não
   mostrar, não pôr no GitHub nem no chat.
3. **Não rodar o `build.ps1` num PC sem essa chave:** ele cria outra e troca o `fonte\ChavePublica.cs`. Uma versão assinada com chave nova é
   recusada por todos os TELARs instalados, e cada PC precisaria do instalador de novo.
4. **Não editar à mão** `version.json`, `telar.exe`, `telar-setup.exe` e `fonte/ChavePublica.cs`: são gerados e precisam bater com a assinatura.
5. **Não afrouxar a segurança da v31.** Este programa dá controle total de um PC:
   - o motor só aceita a rede de casa e o Tailscale (`Motor.Origens`, regras do firewall), com UPnP desligado;
   - o *Aceitar* no PC Forte para aparelho novo, Tailscale e rede Pública;
   - certificado sempre conferido, atualização assinada e instalador conferido e travado até rodar;
   - programas do Windows só pelo caminho completo (classe `Sis`) e DLLs só da System32;
   - `Config` sem quebra de linha nos valores (evita gravar um "aceito" falso).
6. **Não mudar os nomes que os PCs instalados usam:** `%LOCALAPPDATA%\TELAR` (e as chaves do `config.ini`), `%LOCALAPPDATA%\Programs\TELAR`,
   `Program Files\TELAR\motor`, o serviço `TELARMotor` e o endereço do site (`App.SiteUrl`).
7. **Licença GPL-3.0:** o código continua aberto, com as licenças dos componentes em `fonte/LICENCAS.txt`. Componente novo entra lá.
8. Projeto independente: não misturar código, chave ou infraestrutura com o Concorde/CROCOLISO nem com os bots.
9. Nunca pôr aqui IP, nome de PC, código do Tailscale ou senha de alguém.

## Peças do programa

| Arquivo | O que faz |
|---|---|
| `fonte/Telar.cs` | O principal: início (`App`), configuração, atualização, motor e firewall (`Motor`), qualidade, janela do PC Forte (`TelaForte`), Tailscale, microfone, teste de rede, tela virtual (`MonitorVirtual`) |
| `fonte/TelaTV.cs` | Janela do PC da TV: achar o PC Forte, conectar, configurações, reconexão |
| `fonte/Visual.cs` | Cores, cartões e a moldura das janelas |
| `fonte/Setup.cs` | Instalador. Com "remoto" no nome do arquivo, vira o TELAR-Acesso-Remoto |
| `fonte/build.ps1` | Compila, monta o instalador, assina e gera a pasta `site\` |
| `fonte/publicar.ps1` | Confere tudo, copia para este repositório e cria a Release |
| `fonte/tailscale-acl-telar.json` | Regras para colar no painel do Tailscale |
| `index.html` | Página de download |

O motor de transmissão é o Sunshine e o receptor é o Moonlight, usados sem modificação: o TELAR configura e comanda os dois.

O compilador C# é o que vem no Windows (.NET Framework 4): só aceita **C# 5**. Nada de `$"..."`, `?.`, `nameof` ou `=>` em método. Os
arquivos em `fonte/` são UTF-8 **com BOM** (menos o `ChavePublica.cs`): sem isso o PowerShell do Windows estraga os acentos dos `.ps1`.

Registros para investigar problema, em `%LOCALAPPDATA%\TELAR`: `erros.txt` e `acessos.txt` (pode ter dado pessoal: não copiar para cá).

## Como sai uma versão nova (só no PC do Justino)

1. Mudar o código e subir `const int Versao` no `fonte/Telar.cs`. Mudou qualidade ou uso: conferir também `README.md` e `index.html`.
2. `powershell -ExecutionPolicy Bypass -File fonte\build.ps1`: compila, assina e monta a pasta `site\`.
3. Testar em dois PCs (Forte e TV).
4. Com autorização: `fonte\publicar.ps1`. Ele se recusa a publicar se a versão, os arquivos ou a assinatura não baterem; depois envia ao
   `main` e cria a Release `vN` com `TELAR-Setup.exe` e `TELAR-Acesso-Remoto.exe`.

O programa instalado se atualiza sozinho ao abrir, trocando **só o `telar.exe`**. Mudança no motor, no receptor ou nos drivers só chega
com o instalador rodado de novo.

## Testes

Não há testes automáticos. Compilar, transmitir, firewall, serviço e instalador só se testam no **Windows**; a transmissão, com dois PCs, em
casa (cabo e Wi-Fi) e pelo Tailscale. Numa sessão na nuvem dá para ler e editar o código, não para provar que funciona: diga
claramente o que não foi testado.

## Situação em 26/12/2026

- Publicada: v31, com a assinatura conferida (válida para o programa e o instalador).
- O driver de tela virtual (Virtual Display Driver, `MttVDD`) vai dentro do TELAR, mas não aparece no `LICENCAS.txt` nem no `README.md`.
  Falta conferir a licença dele e acrescentar.
