# TELAR

Jogue na TV usando a força do PC da sala. O PC Forte roda o jogo e transmite a tela inteira, o áudio do sistema e recebe teclado, mouse e controle do PC da TV. Em casa vai até **Quad HD 1440p a 120 fps** (ou **4K a 60 fps**). Fora de casa, pelo Tailscale, vira **acesso remoto para trabalho**.

*Streaming de jogos e da área de trabalho entre dois PCs com Windows: captura por hardware, compressão na placa de vídeo (NVIDIA, AMD ou Intel) e transmissão de baixa latência pela rede local.*

## Baixar / Download

- **Instalador para Windows:** [telar-setup.exe](https://github.com/justinocosta007/telar/raw/main/telar-setup.exe)
- **Página do TELAR:** [https://justinocosta007.github.io/telar/](https://justinocosta007.github.io/telar/)
- **Última versão (Releases):** [TELAR-Setup.exe](https://github.com/justinocosta007/telar/releases/latest/download/TELAR-Setup.exe)

Um arquivo só, com tudo dentro: não precisa instalar mais nenhum programa. O instalador pede permissão de administrador uma vez (o motor de transmissão roda como serviço do Windows), cria os atalhos e aparece em *Configurações do Windows → Aplicativos instalados*. O TELAR se atualiza sozinho a partir deste repositório.

Se o Windows mostrar "O Windows protegeu o computador", clique em **Mais informações** e depois em **Executar assim mesmo**.

## Como usar

1. Rode o instalador nos dois PCs. No PC da sala escolha **PC Forte**; no PC da TV escolha **PC da TV**.
2. No PC da TV, o PC Forte aparece sozinho em **Encontrados**, com o status **Online**, **Offline** ou **TELAR desligado** (PC ligado, mas o TELAR fechado nele).
3. Clique nele: **conecta sozinho, sem código**, e abre a tela inteira do PC Forte. Vale na mesma rede e fora de casa pelo Tailscale.
4. Ao fechar, o TELAR mostra o que chegou na TV de verdade: resolução, FPS, quadros perdidos, atraso da rede e tempo de decodificação.

O TELAR do PC Forte abre sozinho quando o Windows liga e fica perto do relógio (fechar a janela não desliga ele). Por ali dá para **encerrar a transmissão** sem desconectar a TV.

## Acessar o PC de alguém em outra cidade

Igual ao AnyDesk, só que a pessoa só faz alguma coisa **uma vez**:

1. A pessoa roda o [TELAR-Acesso-Remoto.exe](https://github.com/justinocosta007/telar/releases/latest/download/TELAR-Acesso-Remoto.exe) (ou o TELAR-Setup.exe escolhendo **PC Forte** e clicando em **Pela internet**). Aparece um **código** grande, e ela te passa esse código.
2. No seu TELAR: **➦ Convidar** (ao lado de "Este dispositivo") → digite o código e o nome → **Convidar** → no navegador, **Connect**.
3. Clique no PC dela (aba **Fora de casa**). Na primeira vez aparece no PC dela "**Fulano quer controlar este computador**" → ela clica em **Aceitar**.
4. Pronto: daí em diante você entra sempre que o PC dela estiver ligado, sem código e sem pedir nada. **Vale nos dois sentidos:** no TELAR dela, *Acessar outro PC → Fora de casa → o seu PC*; aí quem clica em Aceitar é você. Acesso integral (tela, áudio, teclado, mouse, programas de administrador), 1440p a 60 fps. Sem ligação direta pela internet, o TELAR baixa a taxa sozinho para não travar.

No PC Forte as abas separam **Rede de casa** (o PC da TV) e **Fora de casa** (os PCs dos amigos, Online/Offline, clique para entrar). Na rede de casa nada muda. Na primeira vez, ligue a internet no seu PC pelo cartão **Pela internet** (entra com a sua conta do Tailscale). Uma vez só, cole as regras de [`fonte/tailscale-acl-telar.json`](fonte/tailscale-acl-telar.json) no [painel do Tailscale](https://login.tailscale.com/admin/acls/file) e marque cada PC de amigo com a etiqueta `tag:telar-amigo` (*Machines → ⋯ → Edit ACL tags*). Assim o amigo só alcança o TELAR dos seus PCs (nada de pastas, impressoras ou outros serviços) e o PC dele nunca expira.

**60 FPS cravados pela internet** pedem ligação direta (o TELAR mostra "internet sem ligação direta" quando passa por servidor intermediário) e uns 15 a 30 Mbps de *upload* na casa de quem transmite. Antes de abrir, o TELAR mede a internet até o PC de lá e escolhe a taxa sozinho; se a conexão cair, reconecta sozinho.

Durante a transmissão: `Ctrl+Alt+Shift+Q` sai, `Ctrl+Alt+Shift+S` mostra as estatísticas, `Ctrl+Alt+Shift+Z` solta o mouse.

## Segurança (v31)

- Atualização automática só instala versão **assinada** pela chave de publicação (que fica só no PC que publica) e confere o SHA-256 do arquivo.
- Certificado de site sempre conferido (antes o TELAR aceitava qualquer um).
- Motor aceita conexão só da rede de casa e do Tailscale (firewall), sem abrir porta no roteador (UPnP desligado).
- Vídeo e áudio criptografados também na rede de casa (o vídeo, quando o PC da TV tem processador com AES e mais de 2 núcleos; quase todos têm).
- Aparelho **novo** na rede de casa (depois do PC da TV) precisa de *Aceitar* no PC Forte. Do Tailscale, sempre. O aparelho aceito fica guardado pelo endereço e pela placa de rede: outro aparelho com o mesmo endereço não entra no lugar dele.
- Numa rede que o Windows marca como **Pública** (hotel, café) e num PC que só recebe acesso remoto, ninguém entra sozinho: sempre aparece o *Aceitar*. Para o PC da TV entrar sozinho numa instalação nova, a rede de casa precisa estar como *Rede privada* no Windows (o instalador e o botão *Reparar motor* fazem isso).
- A senha interna e a chave do motor só podem ser lidas pelo Windows, por administradores e pela sua conta.
- Instaladores baixados (o do TELAR e o do Tailscale) são conferidos pela assinatura e ficam travados da conferência até o fim da instalação: não dá para trocar o arquivo no meio.
- Microfone virtual só recebe voz da rede de casa e com uma transmissão aberta.
- O TELAR não marca mais a rede do Tailscale como Privada no Windows. O que limita o acesso dos amigos é o firewall acima e as regras do Tailscale.

## Qualidade

| Modo | Uso | Taxa de bits |
|---|---|---|
| Automático com cabo de rede | Quad HD 1440p 120 fps; cai para 60 fps se a TV não aceitar 120 Hz | ~75 Mbps |
| Automático no Wi-Fi | Quad HD 1440p 120 fps (use o Wi-Fi 5 GHz); 60 fps em PC da TV bem simples | 50 Mbps |
| 4K 2160p 60 fps | opção em casa | 80 Mbps |
| Fora de casa | pelo Tailscale, na resolução da sua tela, 60 fps | medida antes de abrir: 70% do que a internet entrega (em 1440p, de 2 a 30 Mbps) |

Durante a transmissão a tela do PC Forte acompanha o FPS da TV (ex.: 144 Hz vira 120 Hz e volta depois), para os quadros saírem em ritmo certinho. A TV usa V-Sync (sem rasgos) e, no Wi-Fi, o ritmo do quadro (imagem mais lisa). Cada quadro tem tamanho limitado, para uma troca brusca de cena não virar engasgo no Wi-Fi.

Todas as opções (resolução, FPS, taxa de bits, V-Sync, HDR, áudio, mouse, controle, codec) ficam em **Configurações** no PC da TV.

Teste opcional, para jogo que fica abaixo dos FPS da transmissão (ex.: 65 FPS numa transmissão de 120): a linha `forte.quadroMaior=1` no `%LOCALAPPDATA%\TELAR\config.ini` do PC Forte deixa cada quadro usar mais taxa. Vem desligado porque pode aumentar as perdas no Wi-Fi e fora de casa.

## Código-fonte

O código do TELAR está em [`fonte/`](fonte). Para gerar o instalador: `fonte\build.ps1` (usa só o compilador C# que já vem no Windows).

O TELAR leva dentro dele componentes de código aberto, sem modificação: o motor de transmissão [Sunshine](https://github.com/LizardByte/Sunshine) (GPL-3.0), o receptor [Moonlight](https://github.com/moonlight-stream/moonlight-qt) (GPL-3.0) e o driver de controle [ViGEmBus](https://github.com/nefarius/ViGEmBus) (BSD-3). Por isso o TELAR também é distribuído sob a [GPL-3.0](LICENSE).
