// TELAR - PC da TV, no estilo AnyDesk: barra para digitar o endereço do PC Forte, "Este dispositivo",
// abas Encontrados / Sessões Recentes / Favoritos com os PCs Fortes em cartões (Online / Offline), e as Configurações.
// Não existe código: na rede de casa ou pelo Tailscale o clique no PC Forte já conecta sozinho.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class PcInfo
{
    public string Ip, Nome;
    public bool Online, Pareado, Ocupado, Favorito;
    public bool Ligado; // o PC responde na rede, mas o motor do TELAR não (TELAR desligado nele)
    public long Ultimo; // última vez que jogou nele (ticks), para "Sessões Recentes"
}

// ---------------- janela principal do PC da TV ----------------
class TelaTV : Casca
{
    readonly Config cfg;
    Panel config;
    readonly List<PcInfo> lista = new List<PcInfo>();
    // status dos PCs conhecidos a cada 10 s (bem leve: uma conexão por PC); a varredura da rede inteira
    // só quando não achou nenhum, no máximo 1x por minuto. Parado enquanto joga.
    readonly System.Windows.Forms.Timer relogio = new System.Windows.Forms.Timer { Interval = 10000 };
    bool procurando;
    DateTime ultimaCompleta = DateTime.MinValue;
    Process jogo; // receptor aberto: enquanto joga, o TELAR fica quieto para não roubar rede nem processador
    DateTime inicioJogo;
    // v31: reconexão automática quando a internet/Wi-Fi derruba a transmissão (até 3 vezes em 10 minutos)
    readonly List<DateTime> reconexoes = new List<DateTime>();
    string desenhado = "";

    static readonly Color Fundo = Cores.Fundo;
    static readonly Color Barra = Cores.Laranja;
    static readonly Color Cinza = Color.FromArgb(150, 150, 150);
    const string AvisoPadrao = "Clique num PC Forte para jogar.   Durante o jogo: Ctrl+Alt+Shift+Q sai  ·  Ctrl+Alt+Shift+Z solta o mouse  ·  Ctrl+Alt+Shift+S estatísticas";

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);

    public TelaTV(Config c) : base("TELAR · PC da TV")
    {
        cfg = c;
        // da v9 em diante o automático já é Quad HD 1440p: quem tinha escolhido 1440p à mão volta para o automático
        if (cfg.Get("tv.res") == "1440") { cfg.Set("tv.res", "auto"); cfg.Salvar(); }
        // v18: no Wi-Fi, FPS escolhido à mão acima de 60 (ex.: 120 com ~40 Mbps) deixa pouco dado por quadro e a imagem
        // falha/pisca em cena rápida: volta uma vez para o automático, que só usa 120 quando sobra taxa
        if (cfg.Get("tv.fpsV18") == "")
        {
            int f; if (Util.WifiAgora() && int.TryParse(cfg.Get("tv.fps"), out f) && f > 60) cfg.Set("tv.fps", "auto");
            cfg.Set("tv.fpsV18", "1"); cfg.Salvar();
        }
        // v29: o FPS tinha ficado em 60 por causa do Forza (o jogo não passava de ~65 no PC Forte); o usuário quer 120 em tudo
        if (cfg.Get("tv.fpsV29") == "")
        {
            if (cfg.Get("tv.fps") == "60") cfg.Set("tv.fps", "auto");
            if (cfg.Get("tv.perfil") == "qualidade") cfg.Set("tv.perfil", "auto");
            cfg.Set("tv.fpsV29", "1"); cfg.Salvar();
        }
        // v21: a taxa aprendida caiu para ~28 Mbps por descartes da tela contados como perda do Wi-Fi: recomeça da medição
        if (cfg.Get("tv.wifiV21") == "") { cfg.Set("tv.wifiAprendido", ""); cfg.Set("tv.wifiV21", "1"); cfg.Salvar(); }
        // v15: som surround (5.1/7.1) numa TV de 2 canais fica mudo ou baixo (a mistura para estéreo abaixa o volume):
        // volta uma vez para estéreo. Quem tem caixa surround pode escolher de novo nas Configurações
        if (cfg.Get("tv.audioV15") == "" ) { if (cfg.Get("tv.audio") != "") cfg.Set("tv.audio", "stereo"); cfg.Set("tv.audioV15", "1"); cfg.Salvar(); }
        string ip = Util.IpLocal();
        Heroi("Este dispositivo", ip == "" ? "sem rede" : ip);
        BotaoHeroi("", "Como usar").Click += delegate { Ajuda(); };
        BotaoHeroi("", "Procurar PCs agora").Click += delegate { Procurar(); };
        Aviso(AvisoPadrao, Cores.Laranja);
        MarcadorEndereco("Digite o endereço remoto (IP do PC Forte)");

        foreach (var s in cfg.Get("tv.pcs").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var x = s.Split('|');
            if (x.Length < 2) continue;
            // v31: só entra na lista o que é endereço de verdade (o que vem do config.ini vai parar na linha de comando do receptor)
            string ipSalvo = Util.IpLimpo(x[0]);
            if (ipSalvo == null || lista.Any(p => p.Ip == ipSalvo)) continue;
            long ult = 0; if (x.Length > 4) long.TryParse(x[4], out ult);
            lista.Add(new PcInfo { Ip = ipSalvo, Nome = Util.NomeLimpo(x[1], ipSalvo), Pareado = x.Length > 2 && x[2] == "1", Favorito = x.Length > 3 && x[3] == "1", Ultimo = ult });
        }

        AbaMudou += delegate { Redesenhar(); };
        Conectar += endereco => ConectarEndereco(endereco);
        AbrirMenu += delegate { MostrarMenu(); };
        DefinirAbas("Em casa", "Sessões Recentes", "Favoritos", "Fora de casa (outra cidade)");
        // aberto pelo PC Forte em "Acessar outro PC": começa nos PCs de fora de casa
        var argsTv = Environment.GetCommandLineArgs().ToList();
        if (argsTv.Contains("--acessar")) Shown += delegate { EscolherAba(3); };
        int iIp = argsTv.IndexOf("--ip");
        string ipDireto = iIp >= 0 && iIp + 1 < argsTv.Count ? Util.IpLimpo(argsTv[iIp + 1]) : null;
        if (ipDireto != null && Util.Confiavel(ipDireto))
        {
            Shown += delegate
            {
                var pc = lista.FirstOrDefault(p => p.Ip == ipDireto);
                if (pc == null)
                {
                    string ap = Config.Carregar().Get("apelido." + ipDireto), host = Util.NomeTailscale(ipDireto);
                    pc = new PcInfo { Ip = ipDireto, Nome = Util.NomeLimpo(ap != "" ? ap + " (" + host + ")" : (host != "" ? host : ipDireto), ipDireto) };
                    lista.Add(pc); Salvar();
                }
                AbrirPC(pc, "Desktop", false);
            };
        }

        relogio.Tick += delegate
        {
            if (WindowState == FormWindowState.Minimized || cfg.Get("tv.procurar") == "0" || Jogando) return;
            bool algumOnline = lista.Any(p => p.Online);
            Procurar(!algumOnline && (DateTime.Now - ultimaCompleta).TotalSeconds >= 55);
        };
        FormClosing += delegate { Salvar(); };
        Shown += delegate
        {
            if (!File.Exists(App.ClienteExe)) BaixarReceptor();
            Procurar(); relogio.Start();
        };
    }

    void LigarTailscale()
    {
        using (var j = new JanelaTailscale()) j.ShowDialog(this);
        ultimaCompleta = DateTime.MinValue;
        Procurar(true);
    }

    // PC Forte que veio da versão antiga pela atualização sozinha não tem o receptor: baixa o instalador novo
    void BaixarReceptor()
    {
        if (MessageBox.Show(this, "Para acessar outro PC falta o receptor do TELAR.\n\nBaixar e instalar agora? (uns 80 MB; o Windows pede permissão)", "TELAR", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Aviso("Baixando o TELAR completo...", Cores.Laranja);
        string papel = cfg.Get("papel") == "forte" ? "--forte" : "--tv";
        // PC que só recebe acesso remoto continua sendo isso depois de reinstalar
        if (papel == "--forte" && Motor.SoAcessoRemoto(cfg)) papel += " --remoto";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                string arq = Path.Combine(Path.GetTempPath(), "TELAR-Setup.exe");
                using (var w = new System.Net.WebClient()) w.DownloadFile("https://github.com/justinocosta007/telar/releases/latest/download/TELAR-Setup.exe", arq);
                // v31: só roda como administrador o instalador que bate com a assinatura publicada.
                // O arquivo fica aberto (ninguém troca, apaga nem renomeia) da conferência até o instalador abrir: antes sobrava
                // um instante entre conferir e rodar em que outro programa podia trocar o arquivo já conferido por outro
                bool confere;
                using (var travado = new FileStream(arq, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    confere = Atualizacao.InstaladorConfere(travado);
                    if (confere) using (Process.Start(new ProcessStartInfo(arq, papel) { UseShellExecute = true, Verb = "runas" })) { }
                }
                if (!confere)
                {
                    try { File.Delete(arq); } catch { }
                    BeginInvoke((Action)(() => Aviso("O instalador baixado não confere com a assinatura do TELAR. Não instalei (segurança). Baixe pelo site oficial.", Cores.Vermelho)));
                    return;
                }
                BeginInvoke((Action)(() => Close()));
            }
            catch (Exception e) { App.AnotarErro(e); try { BeginInvoke((Action)(() => Aviso("Não consegui baixar: " + e.Message, Cores.Vermelho))); } catch { } }
        });
    }

    string G(string chave, string padrao) { string v = cfg.Get("tv." + chave); return v == "" ? padrao : v; }
    bool B(string chave, bool padrao) { string v = cfg.Get("tv." + chave); return v == "" ? padrao : v == "1"; }

    void Salvar()
    {
        // v31: endereço e nome limpos (o nome vem do outro PC pela rede: sem quebra de linha nem os separadores da lista)
        cfg.Set("tv.pcs", string.Join(";", lista.Where(p => Util.IpLimpo(p.Ip) != null).Select(p => Util.IpLimpo(p.Ip) + "|" + Util.NomeLimpo(p.Nome, p.Ip) + "|" + (p.Pareado ? "1" : "0") + "|" + (p.Favorito ? "1" : "0") + "|" + p.Ultimo).ToArray()));
        cfg.Salvar();
    }

    void MostrarMenu()
    {
        var m = new ContextMenuStrip();
        if (Jogando) m.Items.Add("Desconectar do PC Forte (fecha a transmissão)", null, delegate { Desconectar(); });
        // saída de som: TV ou fone ligado neste PC (o som do PC Forte toca onde estiver marcado)
        var som = new ToolStripMenuItem("Saída de som (TV ou fone)");
        foreach (var s in SaidaSom.Listar())
        {
            string id = s[0], nome = s[1];
            var it = new ToolStripMenuItem(nome) { Checked = s[2] == "1" };
            it.Click += delegate
            {
                bool ok = SaidaSom.Usar(id);
                Aviso(ok ? "Som agora em: " + nome + (Jogando ? ". Se não mudar na hora, saia (Ctrl+Alt+Shift+Q) e entre de novo." : ".") : "Não consegui trocar a saída de som.", ok ? Cores.Verde : Cores.Vermelho);
            };
            som.DropDownItems.Add(it);
        }
        if (som.DropDownItems.Count > 0) m.Items.Add(som);
        m.Items.Add("Configurações", null, delegate { MostrarConfig(); });
        m.Items.Add("Adicionar PC pelo endereço...", null, delegate { AdicionarManual(); });
        m.Items.Add("Convidar o PC de outra cidade (código)...", null, delegate
        {
            using (var j = new JanelaConvidar()) j.ShowDialog(this);
            ultimaCompleta = DateTime.MinValue; Procurar(true); EscolherAba(3);
        });
        m.Items.Add("Ligar o acesso pela internet neste PC (Tailscale)...", null, delegate { LigarTailscale(); });
        m.Items.Add("Procurar PCs agora", null, delegate { Procurar(); });
        m.Items.Add("Como usar", null, delegate { Ajuda(); });
        m.Show(bMenu, new Point(bMenu.Width - m.Width, bMenu.Height));
    }

    // fecha a transmissão aberta aqui (o mesmo que Ctrl+Alt+Shift+Q). Os PCs continuam pareados: clicar de novo reconecta
    void Desconectar()
    {
        var aberto = ReceptorTransmitindo();
        try { if (jogo != null && !jogo.HasExited) jogo.Kill(); else if (aberto != null) aberto.Kill(); } catch { }
        Aviso("Desconectado do PC Forte. Clique nele para entrar de novo.", Cores.Laranja);
    }

    // ---------------- transmissão aberta ----------------
    // tem transmissão aberta? (inclusive uma de antes de o TELAR reiniciar para se atualizar)
    bool Jogando
    {
        get
        {
            try { if (jogo != null && !jogo.HasExited) return true; } catch { }
            return Process.GetProcessesByName("telar-cliente").Length > 0 && ReceptorTransmitindo() != null;
        }
    }

    static Process ReceptorTransmitindo()
    {
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='telar-cliente.exe'"))
                foreach (ManagementObject o in q.Get())
                    if (((o["CommandLine"] as string) ?? "").Contains(" stream ")) return Process.GetProcessById(Convert.ToInt32(o["ProcessId"]));
        }
        catch { }
        return null;
    }

    static void TrazerParaFrente(Process p)
    {
        try { p.Refresh(); if (p.MainWindowHandle != IntPtr.Zero) { ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); } } catch { }
    }

    // ---------------- cartões dos PCs ----------------
    void Redesenhar()
    {
        if (!cartoes.Visible || IsDisposed) return;
        Status(lista.Any(p => p.Online));
        IEnumerable<PcInfo> quais =
            abaAtual == 1 ? lista.Where(p => p.Ultimo > 0).OrderByDescending(p => p.Ultimo) :
            abaAtual == 2 ? lista.Where(p => p.Favorito).OrderBy(p => p.Nome) :
            abaAtual == 3 ? lista.Where(p => Util.Tailscale(p.Ip)).OrderByDescending(p => p.Online).ThenBy(p => p.Nome) :
            lista.Where(p => !Util.Tailscale(p.Ip)).OrderByDescending(p => p.Online).ThenByDescending(p => p.Ligado).ThenBy(p => p.Nome);
        quais = quais.ToList();
        // só refaz os cartões se algo mudou (refazer à toa deixava a janela pesada)
        string marca = abaAtual + "|" + procurando + "|" + string.Join(";", quais.Select(p => p.Ip + p.Nome + p.Online + p.Ligado + p.Ocupado + p.Favorito).ToArray());
        if (marca == desenhado) return;
        desenhado = marca;
        cartoes.SuspendLayout();
        LimparCartoes();
        foreach (var pc in quais)
        {
            string l1, selo; Color corSelo;
            if (pc.Ocupado) { l1 = "Conectando..."; selo = "Conectando"; corSelo = Cores.Laranja; }
            else if (pc.Online) { l1 = Util.Tailscale(pc.Ip) ? "Outra cidade · clique para controlar" : "Pronto · clique para jogar"; selo = "Online"; corSelo = Cores.Verde; }
            else if (pc.Ligado) { l1 = "PC ligado, mas o TELAR não responde nele"; selo = "TELAR desligado"; corSelo = Cores.Laranja; }
            else { l1 = procurando ? "Procurando..." : "Desligado ou fora da rede"; selo = "Offline"; corSelo = Cinza; }
            var c = NovoCartao(pc.Nome, l1, pc.Ip + (pc.Favorito ? "  ★" : ""), pc.Online ? Cores.DoNome(pc.Nome) : Color.FromArgb(78, 78, 78),
                pc.Online ? Cartao.Desenho.Pc : Cartao.Desenho.Desligado);
            c.Selo = selo; c.CorSelo = corSelo;
            var info = pc;
            c.Click += delegate { AbrirPC(info, "Desktop", false); };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Jogar (tela inteira)", null, delegate { AbrirPC(info, "Desktop", false); });
            menu.Items.Add("Abrir Steam Big Picture", null, delegate { AbrirPC(info, "Steam Big Picture", false); });
            menu.Items.Add(info.Favorito ? "Tirar dos favoritos" : "Adicionar aos favoritos", null, delegate { info.Favorito = !info.Favorito; Salvar(); Redesenhar(); });
            menu.Items.Add("Conectar de novo", null, delegate { AbrirPC(info, "Desktop", true); });
            menu.Items.Add("Detalhes", null, delegate
            {
                string ultima = cfg.Get("tv.ultima");
                MessageBox.Show(this, "Nome: " + info.Nome + "\nEndereço: " + info.Ip + "\nStatus: " + (info.Online ? "Online" : info.Ligado ? "ligado, mas o TELAR não responde nele" : "Offline") +
                    (ultima != "" ? "\n\n" + ultima : ""), "TELAR");
            });
            menu.Items.Add("Esquecer este PC", null, delegate { lista.Remove(info); Salvar(); Redesenhar(); });
            c.ContextMenuStrip = menu;
        }
        if (cartoes.Controls.Count == 0)
            TextoVazio(abaAtual == 3 ? (File.Exists(App.TailscaleExe) && Util.IpTailscale() != "" ?
                           (procurando ? "Procurando PCs de outra cidade..." : "Nenhum PC de fora ainda. Na outra casa, rode o TELAR-Acesso-Remoto.exe e abra aqui o link que a pessoa mandar.") :
                           "Para ver PCs de outra cidade, ligue o Tailscale neste PC: menu ☰ → PCs de outra cidade (Tailscale).") :
                       abaAtual == 1 ? "Os PCs em que você jogar vão aparecer aqui." :
                       abaAtual == 2 ? "Clique com o botão direito num PC e escolha \"Adicionar aos favoritos\"." :
                       procurando ? "Procurando o PC Forte na rede..." :
                       "Nenhum PC Forte encontrado. Confira se o TELAR está instalado e ligado nele, ou digite o endereço lá em cima.");
        cartoes.ResumeLayout();
    }

    void Procurar() { Procurar(true); }
    void Procurar(bool completa)
    {
        if (procurando) return;
        procurando = true;
        if (completa) ultimaCompleta = DateTime.Now;
        var conhecidos = lista.Select(p => p.Ip).ToList();
        Redesenhar();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            List<string> achados;
            try { achados = Util.ProcurarPCsForte(conhecidos, completa); } catch { achados = new List<string>(); }
            // os conhecidos que não responderam: o PC está desligado ou só o TELAR está desligado nele?
            var ligados = new HashSet<string>();
            try { foreach (var ip in conhecidos.Where(ip => !achados.Any(a => a.StartsWith(ip + "|")))) if (Util.Ligado(ip)) ligados.Add(ip); } catch { }
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    procurando = false;
                    foreach (var pc in lista) if (!pc.Ocupado) { pc.Online = false; pc.Ligado = ligados.Contains(pc.Ip); }
                    var apelidos = Config.Carregar(); // o nome dado em Convidar (ex.: "Marcos - loja") vale mais que o do Windows
                    foreach (var a in achados)
                    {
                        var x = a.Split('|');
                        if (x.Length < 2) continue;
                        var pc = lista.FirstOrDefault(p => p.Ip == x[0]);
                        if (pc == null) { pc = new PcInfo { Ip = x[0] }; lista.Add(pc); }
                        string apelido = apelidos.Get("apelido." + x[0]);
                        pc.Nome = Util.NomeLimpo(apelido != "" ? apelido + " (" + x[1] + ")" : x[1], x[0]); pc.Online = true; pc.Ligado = true;
                    }
                    Salvar();
                    Redesenhar();
                }));
            }
            catch { procurando = false; }
        });
    }

    void AdicionarManual()
    {
        string ip = Perguntar("Adicionar PC", "Digite o endereço do PC Forte (aparece no TELAR de lá).\nFora de casa use o endereço do Tailscale, que começa com 100.");
        if (!string.IsNullOrEmpty(ip)) ConectarEndereco(ip.Trim(), false);
    }

    // barra de endereço: digitou o IP e apertou Enter / seta
    void ConectarEndereco(string endereco) { ConectarEndereco(endereco, true); }
    void ConectarEndereco(string endereco, bool jogar)
    {
        if (endereco == "") { Aviso("Digite o endereço do PC Forte (ex.: 192.168.0.10) e aperte Enter.", Cores.Laranja); return; }
        // v31: só aceita endereço de verdade (números e pontos). Antes qualquer texto digitado era guardado na lista
        string limpo = Util.IpLimpo(endereco);
        if (limpo == null) { Aviso("Esse não é um endereço válido. Digite só os números e os pontos, como aparece no TELAR do PC Forte (ex.: 192.168.0.10 ou 100.80.1.2).", Cores.Vermelho); return; }
        if (!Util.Confiavel(limpo)) { Aviso("O TELAR conecta a PCs da sua rede de casa ou do seu Tailscale (endereço 100.x).", Cores.Vermelho); return; }
        endereco = limpo;
        var pc = lista.FirstOrDefault(p => p.Ip == endereco);
        if (pc == null) { pc = new PcInfo { Ip = endereco, Nome = endereco }; lista.Add(pc); }
        Salvar(); Redesenhar();
        if (jogar) AbrirPC(pc, "Desktop", false); else Procurar();
    }

    // clicar num PC: se já está conectado abre direto; se não, conecta sozinho (sem código) e abre.
    void AbrirPC(PcInfo pc, string app, bool conectarDeNovo)
    {
        if (pc.Ocupado) return;
        var aberto = ReceptorTransmitindo();
        if (aberto != null) { TrazerParaFrente(aberto); Aviso("A transmissão já está aberta.   Ctrl+Alt+Shift+Q fecha.", Cores.Laranja); return; }
        if (Util.IpLimpo(pc.Ip) == null || !Util.Confiavel(pc.Ip)) { Aviso("O TELAR conecta a PCs da sua rede de casa ou do seu Tailscale (endereço 100.x).", Cores.Vermelho); return; }
        pc.Ip = Util.IpLimpo(pc.Ip);
        pc.Ocupado = true; Redesenhar();
        Aviso(Util.Tailscale(pc.Ip) && !pc.Pareado ? "Conectando a " + pc.Nome + "... na primeira vez a pessoa precisa clicar em Aceitar no computador dela (até 2 minutos)." : "Conectando a " + pc.Nome + "...", Cores.Laranja);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            // de outra cidade: acha o caminho mais curto pela internet antes (ligação direta ou servidor intermediário)
            if (Util.Tailscale(pc.Ip)) Util.CaminhoTailscale(pc.Ip);
            int c = conectarDeNovo ? -1 : Listar(pc.Ip);
            if (c != 0) c = ConectarSozinho(pc.Ip) ? 0 : c;
            bool ligado = c != 0 && Util.Ligado(pc.Ip);
            // Wi-Fi de casa: mede a rede de verdade até o PC Forte (1 s a 160 Mbps) antes de escolher taxa e FPS
            if (c == 0 && Util.WifiAgora() && !Util.Tailscale(pc.Ip))
            {
                BeginInvoke((Action)(() => Aviso("Medindo o Wi-Fi até " + pc.Nome + "...", Cores.Laranja)));
                Medicao = TesteRede.Medir(pc.Ip, 160, 1000);
            }
            // v31: de outra cidade também mede a internet de verdade (o upload da casa de lá é o limite) antes de escolher a taxa.
            // Pelo servidor intermediário (DERP) não mede: lá a taxa já fica baixa de propósito
            else if (c == 0 && Util.Tailscale(pc.Ip) && !Util.TailscaleIntermediario(pc.Ip))
            {
                BeginInvoke((Action)(() => Aviso("Medindo a internet até " + pc.Nome + "...", Cores.Laranja)));
                Medicao = TesteRede.Medir(pc.Ip, SondaFora, 1000);
                if (Medicao != null) App.Anotar("internet até " + pc.Ip + ": " + Medicao);
            }
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    pc.Ocupado = false;
                    if (c == 0) { pc.Pareado = true; pc.Online = true; pc.Ligado = true; Salvar(); Redesenhar(); Jogar(pc, app); return; }
                    Salvar(); Redesenhar();
                    Aviso("Não consegui conectar em " + pc.Nome + ". " +
                        (pc.Online ? "Confira se o TELAR está ligado no PC Forte (ícone perto do relógio) e tente de novo." :
                         ligado ? "O PC está ligado, mas o TELAR não respondeu nele." : "Ele parece desligado ou fora da rede."), Cores.Vermelho);
                }));
            }
            catch { }
        });
    }

    // conexão sem código (rede de casa ou Tailscale): os dois lados calculam o mesmo número a partir da
    // identidade do motor do PC Forte, e o TELAR de lá confirma sozinho em cerca de 3 segundos
    static bool ConectarSozinho(string ip)
    {
        string[] info = null;
        for (int i = 0; i < 3 && (info == null || info[1] == ""); i++) { info = Util.InfoMotor(ip, 4000); if (info == null) Thread.Sleep(1000); }
        if (info == null || info[1] == "") return false;
        string pin = Util.CodigoDaRede(info[1]);
        // de outra cidade, na primeira vez, a pessoa de lá clica em Aceitar: espera até 2 minutos
        bool fora = Util.Tailscale(ip);
        for (int tentativa = 0; tentativa < (fora ? 1 : 2); tentativa++)
        {
            Process p = null;
            try
            {
                p = Receptor.Abrir("pair \"" + ip + "\" --pin " + pin, true);
                var fim = DateTime.Now.AddSeconds(fora ? 125 : 12);
                Thread.Sleep(2500);
                while (DateTime.Now < fim)
                {
                    if (Listar(ip) == 0) return true;
                    if (p.HasExited) break;
                    Thread.Sleep(1500);
                }
            }
            catch { }
            finally { try { if (p != null && !p.HasExited) p.Kill(); } catch { } }
            Thread.Sleep(1000);
            if (Listar(ip) == 0) return true;
        }
        return false;
    }

    // 0 = este PC da TV já está conectado ao PC Forte desse endereço
    static int Listar(string ip)
    {
        try
        {
            var psi = new ProcessStartInfo(App.ClienteExe, "list \"" + ip + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(App.ClienteExe) };
            using (var p = Process.Start(psi))
            {
                // v31: as duas saídas são lidas em segundo plano. Antes a leitura esperava o receptor fechar a saída ANTES de
                // começar a contar os 20 s: com o receptor travado (PC Forte sumiu no meio), o "Conectando..." nunca acabava
                p.OutputDataReceived += delegate { }; p.ErrorDataReceived += delegate { };
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return -999; }
                return p.ExitCode;
            }
        }
        catch { return -998; }
    }

    void Jogar(PcInfo pc, string app)
    {
        var plano = Plano(pc.Ip);
        pc.Ultimo = DateTime.Now.Ticks; Salvar();
        Aviso("Abrindo " + pc.Nome + " em " + plano.Largura + "x" + plano.Altura + " a " + plano.Fps + " FPS, " + (plano.Kbps / 1000) + " Mbps" + (plano.Aviso != "" ? "  ·  " + plano.Aviso : "") + ".   Ctrl+Alt+Shift+Q volta para cá.", Cores.Laranja);
        relogio.Stop();
        try
        {
            inicioJogo = DateTime.Now;
            jogo = Receptor.Abrir(Argumentos(pc.Ip, app, plano, cfg), false);
            jogo.EnableRaisingEvents = true;
            // o receptor mais rápido que o normal; o TELAR minimizado e parado até o jogo fechar
            try { jogo.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            // microfone deste PC (o do fone) vai para o PC Forte enquanto a transmissão estiver aberta
            // só em casa: no acesso a PC de outra pessoa (Tailscale) o microfone não sai daqui
            // fone Bluetooth (ex.: JBL): usar o microfone dele derruba o som para o modo de ligação (mono, abafado, baixo).
            // Só usa se a pessoa marcar "usar mesmo o microfone do fone Bluetooth" nas Configurações
            string micBt = B("microfone", true) && !plano.Fora ? Microfone.MicrofoneBluetooth() : "";
            if (B("microfone", true) && !plano.Fora && (micBt == "" || B("micBluetooth", false)))
            {
                var receptor = jogo;
                Microfone.Enviar(pc.Ip, () => { try { return !receptor.HasExited; } catch { return false; } });
            }
            DateTime desde = inicioJogo;
            jogo.Exited += delegate
            {
                if (IsDisposed) return;
                // o que a TV recebeu de verdade (resolução, FPS, perdas), lido no registro do receptor
                var resumo = ResumoUltimaTransmissao(desde);
                // Wi-Fi de casa com taxa automática: aprende a taxa da próxima vez com as perdas desta
                if (resumo != null && plano.Wifi && !plano.Fora && G("bitrate", "auto") == "auto")
                    try { WifiAprendeu(cfg, plano.Kbps, double.Parse(resumo[2], CultureInfo.InvariantCulture), (DateTime.Now - desde).TotalMinutes); } catch { }
                // v31: de outra cidade também aprende a taxa que a internet aguentou (por PC)
                if (resumo != null && plano.Fora && G("bitrate", "auto") == "auto")
                    try { ForaAprendeu(cfg, pc.Ip, plano.Kbps, double.Parse(resumo[2], CultureInfo.InvariantCulture), (DateTime.Now - desde).TotalMinutes); } catch { }
                // v31: e aprende se aquele PC manda quadros repetidos (chegaram bem mais quadros do que os pedidos).
                // Os repetidos gastam ~2 Mbps da internet por fora da taxa do vídeo: da próxima vez a taxa já desconta isso
                if (resumo != null && plano.Fora && (DateTime.Now - desde).TotalMinutes >= 1)
                    try
                    {
                        double chegou = double.Parse(resumo[4], CultureInfo.InvariantCulture), pedido = double.Parse(resumo[5], CultureInfo.InvariantCulture);
                        if (chegou > 0 && pedido > 0) { cfg.Set("tv.foraRepete." + pc.Ip, chegou > pedido * 1.3 ? "1" : "0"); cfg.Salvar(); }
                    }
                    catch { }
                // v31: a transmissão caiu pela rede (não foi você que saiu)? reconecta sozinho
                bool caiu = (DateTime.Now - desde).TotalSeconds > 20 && B("reconectar", true) && CaiuPelaRede(desde);
                if (caiu)
                {
                    lock (reconexoes) { reconexoes.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 10); caiu = reconexoes.Count < 3; if (caiu) reconexoes.Add(DateTime.Now); }
                }
                if (caiu)
                {
                    App.Anotar("transmissão com " + pc.Ip + " caiu pela rede: reconectando");
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            jogo = null;
                            Aviso("A conexão com " + pc.Nome + " caiu. Reconectando sozinho...", Cores.Laranja);
                            var t = new System.Windows.Forms.Timer { Interval = 2000 };
                            t.Tick += delegate { t.Stop(); t.Dispose(); if (!IsDisposed && jogo == null) AbrirPC(pc, app, false); };
                            t.Start();
                        }));
                    }
                    catch { }
                    return;
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        jogo = null;
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        Activate();
                        if (resumo != null)
                        {
                            var antigos = cfg.Get("tv.historico").Split(new[] { '¦' }, StringSplitOptions.RemoveEmptyEntries).Take(9);
                            cfg.Set("tv.historico", string.Join("¦", new[] { resumo[3] }.Concat(antigos).ToArray()));
                        }
                        if (resumo != null) { cfg.Set("tv.ultima", resumo[0]); cfg.Salvar(); Aviso(resumo[0], resumo[1] == "1" ? Cores.Verde : Cores.Laranja); }
                        else Aviso(AvisoPadrao, Cores.Laranja);
                        relogio.Start();
                        Procurar(false);
                    }));
                }
                catch { }
            };
            WindowState = FormWindowState.Minimized;
        }
        catch (Exception e)
        {
            jogo = null; relogio.Start();
            Aviso("Não consegui abrir o receptor: " + e.Message + ". Rode o TELAR-Setup.exe de novo.", Cores.Vermelho);
        }
    }

    // o receptor grava um registro na pasta dele cada vez que abre; o da transmissão diz a resolução e os FPS que
    // chegaram aqui de verdade e quantos quadros se perderam.
    // Devolve { texto, "1" se ficou bom, % perdida na rede, linha do histórico, FPS que chegaram, FPS pedidos }.
    static string[] ResumoUltimaTransmissao(DateTime desde)
    {
        try
        {
            var arqs = new DirectoryInfo(Path.GetDirectoryName(App.ClienteExe)).GetFiles("Moonlight-*.log").OrderByDescending(f => f.LastWriteTime).ToList();
            foreach (var velho in arqs.Skip(30)) try { velho.Delete(); } catch { } // o receptor cria um por vez que abre
            foreach (var f in arqs.Take(12))
            {
                if (f.LastWriteTime < desde.AddSeconds(-5)) break;
                string txt;
                using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs)) txt = r.ReadToEnd();
                var v = Regex.Match(txt, @"Video stream is (\d+)x(\d+)x(\d+)");
                if (!v.Success) continue;
                Func<string, double> N = padrao =>
                {
                    var m = Regex.Match(txt, padrao); double d;
                    return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : -1;
                };
                // tudo medido pelo receptor (bloco "Global video stats" do registro dele); o que faltar vira "indisponível"
                double fps = N(@"Rendering frame rate: ([\d.]+) FPS"), chegou = N(@"Incoming frame rate from network: ([\d.]+) FPS"),
                       decFps = N(@"Decoding frame rate: ([\d.]+) FPS"), host = N(@"Host processing latency min/max/average: [\d.]+/[\d.]+/([\d.]+) ms"),
                       rede = N(@"Frames dropped by your network connection: ([\d.]+)%"), ritmo = N(@"Frames dropped due to network jitter: ([\d.]+)%"),
                       lat = N(@"Average network latency: (\d+) ms"), varLat = N(@"Average network latency: \d+ ms \(variance: ([\d.]+) ms\)"),
                       dec = N(@"Average decoding time: ([\d.]+) ms"), fila = N(@"Average frame queue delay: ([\d.]+) ms"),
                       rend = N(@"Average rendering time \(including monitor V-sync latency\): ([\d.]+) ms");
                int pedido;
                if (!int.TryParse(v.Groups[3].Value, out pedido) || pedido <= 0) continue;
                Func<double, string, string, string> M = (x, fmt, un) => x >= 0 ? x.ToString(fmt) + un : "indisponível";
                // v31: PC Forte com "minimum_fps_target 120" numa transmissão de 60 FPS manda ~60 quadros REPETIDOS por segundo
                // além dos 60 de verdade. O receptor joga fora o que passa do pedido e conta isso como "perdido por jitter"
                // (~50%), mas não faltou imagem nenhuma: são cópias do quadro anterior. Tira essa parte da conta, senão toda
                // transmissão de fora aparecia como ruim e com o conselho errado de desligar a V-Sync
                double repetidos = chegou > pedido * 1.15 ? (chegou - pedido) / chegou * 100 : 0;
                double ritmoBruto = ritmo;
                if (ritmo >= 0 && repetidos > 0) ritmo = Math.Max(0, ritmo - repetidos);
                // com quadros repetidos a tela pode ter mostrado mais quadros do que os pedidos: os de verdade são no máximo os pedidos
                string s = "Última transmissão: " + v.Groups[1].Value + "x" + v.Groups[2].Value + " a " + (fps >= 0 ? (repetidos > 0 ? Math.Min(fps, pedido) : fps).ToString("0") : "?") + " de " + pedido + " FPS";
                double perdidos = Math.Max(0, rede) + Math.Max(0, ritmo);
                if (rede >= 0) s += "  ·  quadros perdidos " + perdidos.ToString("0.0") + "%";
                if (lat >= 0) s += "  ·  rede " + lat.ToString("0") + " ms";
                if (dec >= 0) s += "  ·  decodificação " + dec.ToString("0.0") + " ms";
                if (host >= 0) s += "  ·  PC Forte " + host.ToString("0.0") + " ms";
                // latência somada das etapas medidas (captura+codificação no PC Forte, rede, decodificação, fila, tela)
                double total = 0; bool temTudo = true;
                foreach (var x in new[] { host, lat, dec, fila, rend }) { if (x >= 0) total += x; else temTudo = false; }
                // qual etapa não entregou os FPS pedidos
                string gargalo = "";
                // primeiro o descarte na tela (era o maior problema medido), depois o que chegou
                if (ritmo >= 3) gargalo = "a TV mostrou " + M(fps, "0", "") + " de " + M(chegou, "0", "") + " FPS que chegaram: este PC descartou " + ritmo.ToString("0") + "% ao sincronizar com a tela (desligue a V-Sync), não foi o Wi-Fi";
                else if (chegou >= 0 && chegou < pedido * 0.95) gargalo = "chegaram só " + chegou.ToString("0") + " FPS: " + (rede >= 1.5 && chegou * (1 + rede / 100) >= pedido * 0.9 ? "o Wi-Fi perdeu " + rede.ToString("0.0") + "%" : "o PC Forte mandou menos (o jogo ou a área de trabalho estava abaixo de " + pedido + " FPS, ou a rede estava ocupada)");
                else if (dec >= 0 && dec > 1000.0 / pedido * 0.8) gargalo = "a decodificação leva " + dec.ToString("0.0") + " ms, perto do limite de " + (1000.0 / pedido).ToString("0.0") + " ms por quadro: o gargalo é este PC";
                else if (fps >= 0 && fps < pedido * 0.95) gargalo = "chegaram " + M(chegou, "0", "") + " FPS mas a tela mostrou " + fps.ToString("0") + ": o gargalo é a renderização/TV deste PC";
                else if (ritmo >= 3) gargalo = "este PC descartou " + ritmo.ToString("0") + "% dos quadros ao sincronizar com a tela (V-Sync/ritmo do quadro), não foi o Wi-Fi";
                else if (rede >= 1.5) gargalo = "o Wi-Fi perdeu " + rede.ToString("0.0") + "% dos quadros (isso pisca a imagem)";
                bool bom = gargalo == "";
                if (!bom) s += "  ·  " + gargalo;
                // histórico detalhado (Configurações > Estatísticas), as 10 últimas
                string linha = DateTime.Now.ToString("dd/MM HH:mm") + " | " + v.Groups[1].Value + "x" + v.Groups[2].Value + " pedido " + pedido + " FPS" +
                    " | recebido " + M(chegou, "0.0", "") + " · decodificado " + M(decFps, "0.0", "") + " · mostrado " + M(fps, "0.0", "") + " FPS" +
                    " | perdidos rede " + M(rede, "0.00", "%") + " · jitter " + M(ritmo, "0.00", "%") +
                    (repetidos > 0 ? " (o receptor contou " + M(ritmoBruto, "0.0", "%") + ", mas ~" + repetidos.ToString("0") + "% eram quadros repetidos pelo PC Forte, que não fazem falta)" : "") +
                    " | PC Forte (captura+codificação) " + M(host, "0.0", " ms") + " · rede " + M(lat, "0", " ms") + " (variação " + M(varLat, "0", " ms") + ")" +
                    " · decodificação " + M(dec, "0.00", " ms") + " · fila " + M(fila, "0.00", " ms") + " · tela " + M(rend, "0.00", " ms") +
                    " | total " + (temTudo ? total.ToString("0.0") + " ms (soma das etapas medidas)" : "indisponível") +
                    (Medicao != null && (DateTime.Now - Medicao.Quando).TotalHours < 3 ? " | teste de rede: " + Medicao : "") +
                    (bom ? " | OK" : " | " + gargalo);
                // para aprender a taxa do Wi-Fi conta só a perda da rede (o descarte da tela não é culpa do Wi-Fi)
                return new[] { s, bom ? "1" : "0", rede >= 0 ? rede.ToString(CultureInfo.InvariantCulture) : "-1", linha.Replace("\n", " ").Replace("¦", "|"),
                    chegou.ToString(CultureInfo.InvariantCulture), pedido.ToString() };
            }
        }
        catch { }
        return null;
    }

    // o registro do receptor desta transmissão mostra queda pela rede? ("Connection terminated" aparece quando a
    // conexão morre sozinha; quando você sai com Ctrl+Alt+Shift+Q ele não aparece)
    static bool CaiuPelaRede(DateTime desde)
    {
        try
        {
            var f = new DirectoryInfo(Path.GetDirectoryName(App.ClienteExe)).GetFiles("Moonlight-*.log").OrderByDescending(x => x.LastWriteTime).FirstOrDefault();
            if (f == null || f.LastWriteTime < desde.AddSeconds(-5)) return false;
            string txt;
            using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) txt = r.ReadToEnd();
            return txt.Contains("Connection terminated") || txt.Contains("Terminating connection due to lack");
        }
        catch { return false; }
    }

    // de outra cidade: guarda por PC a taxa que a internet aguentou (sobe 10% sem perdas, desce 25% com perdas)
    public static void ForaAprendeu(Config cfg, string ip, int kbpsUsado, double perdidos, double minutos)
    {
        if (kbpsUsado <= 0 || perdidos < 0) return;
        int novo = kbpsUsado;
        if (perdidos >= 1.5) novo = (int)(kbpsUsado * 0.75);
        else if (perdidos < 0.3 && minutos >= 2) novo = (int)(kbpsUsado * 1.1);
        // v31: o piso desce de 5 para 2 Mbps: numa internet fraca a taxa aprendida precisa poder ficar abaixo de 5
        novo = Math.Max(2000, Math.Min(40000, novo)) / 1000 * 1000;
        cfg.Set("tv.foraAprendido." + ip, novo.ToString()); cfg.Salvar();
    }
    // taxa (Mbps) do teste de internet feito antes de abrir um PC de outra cidade
    const int SondaFora = 50;

    // ---------------- plano de transmissão ----------------
    public class PlanoTx { public int Largura, Altura, Fps, Kbps; public bool Fora, Wifi; public string Aviso = ""; }
    // última medição real do Wi-Fi até o PC Forte (vale por 2 minutos)
    public static TesteRede.Resultado Medicao;

    // em tela cheia o receptor muda a TV para a taxa de atualização do FPS (ex.: 120 Hz), então vale a maior que ela aceita
    PlanoTx Plano(string ip) { return Resolver(ip, cfg, G("exibicao", "fullscreen") == "fullscreen" ? Tela.MaxHz() : Tela.Atual()[2], Util.WifiAgora()); }

    // PC da TV simples (poucos núcleos) decodifica 1440p 120 com dificuldade e trava tudo
    public static bool PcFraco { get { return Environment.ProcessorCount <= 4; } }

    public static PlanoTx Resolver(string ip, Config cfg, int hz) { return Resolver(ip, cfg, hz, false); }
    public static PlanoTx Resolver(string ip, Config cfg, int hz, bool wifi)
    {
        Func<string, string, string> G = (k, d) => { string v = cfg.Get("tv." + k); return v == "" ? d : v; };
        var p = new PlanoTx { Fora = Util.Tailscale(ip) && G("foraAuto", "1") == "1", Wifi = wifi };
        string res = G("res", "auto"), fps = G("fps", "auto"), br = G("bitrate", "auto");
        // v31: valor estranho no config.ini (arquivo mexido à mão ou estragado) volta para o automático em vez de
        // derrubar o TELAR com erro na hora de abrir a transmissão
        int n;
        if (res != "auto" && (!int.TryParse(res, out n) || (n != 720 && n != 1080 && n != 1440 && n != 2160))) res = "auto";
        if (fps != "auto" && (!int.TryParse(fps, out n) || n < 10 || n > 480)) fps = "auto";
        if (br != "auto" && (!int.TryParse(br, out n) || n < 500 || n > 500000)) br = "auto";
        // em casa o automático manda sempre Quad HD 1440p (a resolução nativa do PC Forte: sem reduzir a imagem lá
        // e ampliar de novo aqui, que é o que deixava borrado); num PC da TV bem simples vai a 60 FPS
        bool so60 = !p.Fora && PcFraco;
        // fora de casa é acesso remoto para trabalho: usa a resolução da tela daqui (texto nítido, sem escala)
        int alturaTela = Tela.Atual()[1];
        int foraAltura = alturaTela >= 1440 ? 1440 : alturaTela >= 1080 ? 1080 : 720;
        p.Altura = res == "auto" ? (p.Fora ? foraAltura : 1440) : int.Parse(res);
        p.Largura = p.Altura == 2160 ? 3840 : p.Altura == 1440 ? 2560 : p.Altura == 1080 ? 1920 : 1280;
        p.Fps = fps == "auto" ? (so60 ? 60 : hz >= 119 ? 120 : 60) : int.Parse(fps);
        if (p.Fps > 60 && hz < p.Fps - 1)
        {
            p.Aviso = "a TV está em " + hz + " Hz, usando " + (hz >= 119 ? 120 : 60) + " FPS";
            p.Fps = hz >= 119 ? 120 : 60;
        }
        if (p.Fora && p.Fps > 60) { p.Fps = 60; p.Aviso = "modo trabalho: 60 FPS"; }
        if (so60 && fps == "auto") p.Aviso = "PC da TV simples: 60 FPS para não travar";
        string perfil = G("perfil", "auto");
        // perfil Qualidade máxima: 60 FPS (cada quadro recebe o dobro de dados que a 120)
        if (perfil == "qualidade" && fps == "auto" && p.Fps > 60) p.Fps = 60;
        int auto = BitrateAuto(p.Altura, p.Fps, p.Fora);
        // sem ligação direta, o Tailscale passa por um servidor intermediário, que aguenta menos: taxa menor para não travar
        if (p.Fora && Util.TailscaleIntermediario(ip)) { auto = Math.Min(auto, 8000); p.Aviso = "internet sem ligação direta: taxa menor para não travar"; }
        else if (p.Fora)
        {
            // v31: a taxa de fora sai da internet medida agora (70% do que chegou; menos se perdeu pacotes) e do que
            // as últimas transmissões com este PC aguentaram. Teto: 30 Mbps em 1440p, 20 em 1080p (60 FPS bem nítidos)
            int teto = p.Altura >= 1440 ? 30000 : p.Altura >= 1080 ? 20000 : 12000;
            int aprendido; int.TryParse(cfg.Get("tv.foraAprendido." + ip), out aprendido);
            var m = Medicao;
            if (m != null && m.Ip == ip && (DateTime.Now - m.Quando).TotalMinutes < 2)
            {
                // O teste manda 50 Mbps. Se chegou bem menos que isso (menos de 80%), a internet de lá é MENOR que o teste: o que
                // "se perdeu" foi o que não coube, não defeito da linha, e o que chegou É o tamanho da internet. Antes essa sobra
                // contava como perda e a taxa caía para 40% (internet de 20 Mbps ficava com 8, quando aguenta ~14).
                bool naoCoube = m.Pedido > 0 && m.Mbps < m.Pedido * 0.8;
                double fator = naoCoube || m.Perda < 1 ? 0.7 : m.Perda < 3 ? 0.55 : 0.4;
                int medido = (int)(m.Mbps * fator * 1000);
                // PC Forte que repete quadros (minimum_fps_target 120 numa transmissão de 60 FPS) gasta ~2 Mbps a mais do que a
                // taxa pedida: cada quadro repetido sai como 3 pacotes cheios. Sem saber ainda se aquele PC repete, conta que sim
                if (cfg.Get("tv.foraRepete." + ip) != "0") medido -= 2000;
                if (aprendido > 0) medido = Math.Min(medido, aprendido + aprendido / 4);
                // piso de 2 Mbps (era 5): com internet de 5 Mbps o piso antigo pedia mais do que a linha inteira e travava tudo
                auto = Math.Max(2000, Math.Min(teto, medido)) / 1000 * 1000;
                p.Aviso = "internet medida: " + m + (auto < 5000 ? " (internet fraca: a imagem fica com menos definição)" : "");
            }
            else if (aprendido > 0) { auto = Math.Max(2000, Math.Min(teto, aprendido)); p.Aviso = "taxa aprendida com este PC"; }
        }
        if (wifi && !p.Fora)
        {
            // Wi-Fi: a taxa sai da medição, não de um número fixo. Ponto de partida = 40% da velocidade de ligação que o
            // Windows mede agora (o Wi-Fi entrega na prática metade disso, e sobra folga para não perder pacotes).
            // Depois de cada jogo o TELAR aprende com o que a TV recebeu de verdade (WifiAprendeu): sobe 10% quando
            // não perdeu nada, desce 20% quando perdeu quadros. Muda devagar para a qualidade não ficar oscilando.
            int aprendido; int.TryParse(cfg.Get("tv.wifiAprendido"), out aprendido);
            var m = Medicao;
            bool medido = m != null && m.Ip == ip && (DateTime.Now - m.Quando).TotalMinutes < 2;
            int wifiKbps;
            string origem;
            if (medido)
            {
                // medição real: usa 75% do que chegou (folga para os quadros maiores das cenas rápidas); menos se perdeu pacotes
                double fator = m.Perda < 1 ? 0.75 : m.Perda < 3 ? 0.65 : 0.5;
                wifiKbps = (int)(m.Mbps * fator) * 1000;
                // jogo anterior perdeu quadros com uma taxa menor que essa: não passa muito dela
                if (aprendido > 0) wifiKbps = Math.Min(wifiKbps, aprendido + aprendido / 4);
                origem = "medido " + m.ToString();
            }
            else
            {
                int teto = TetoWifi();
                wifiKbps = aprendido > 0 ? Math.Min(aprendido, teto + teto / 5) : Math.Min(teto, 60000);
                origem = "estimado pela velocidade de ligação (o PC Forte não respondeu ao teste)";
            }
            wifiKbps = Math.Max(15000, Math.Min(110000, wifiKbps)) / 1000 * 1000;
            // v29: o usuário prefere 120 sempre (menus e mouse bem mais fluidos); quem quer 60 escolhe na mão ou no perfil Qualidade.
            // (Até a v28 o automático caía para 60 FPS quando o Wi-Fi entregava menos de ~40 Mbps em 1440p. v31: esse trecho,
            // que estava desligado desde a v29, foi tirado do código; o comportamento é o mesmo da v30.)
            // v26: medido no Forza: a 68 Mbps o Wi-Fi perdeu pacotes em rajada (1,35%, 340 IDR); a 50 Mbps, 0,3-0,75% sem rajada
            auto = Math.Min(wifiKbps, p.Fps > 60 ? 55000 : 60000);
            p.Aviso = "Wi-Fi " + origem;
        }
        p.Kbps = br == "auto" ? auto : int.Parse(br);
        return p;
    }

    // maior taxa que o Wi-Fi atual aguenta com folga: 40% da velocidade de ligação medida pelo Windows (20 a 150 Mbps).
    // Sinal fraco (abaixo de 60%) varia muito: usa só 30%
    public static int TetoWifi()
    {
        var w = Util.WifiLigacao();
        if (w == null) return 50000;
        double fator = w[1] >= 0 && w[1] < 60 ? 0.30 : 0.40;
        return Math.Max(20000, Math.Min(150000, (int)(w[0] * fator) * 1000)) / 1000 * 1000;
    }

    // depois do jogo no Wi-Fi: ajusta a taxa da próxima vez pelo que a TV recebeu de verdade
    public static void WifiAprendeu(Config cfg, int kbpsUsado, double perdidos, double minutos)
    {
        if (kbpsUsado <= 0 || perdidos < 0) return;
        int novo = kbpsUsado;
        if (perdidos >= 1.5) novo = (int)(kbpsUsado * 0.8);
        else if (perdidos < 0.3 && minutos >= 2) novo = (int)(kbpsUsado * 1.1);
        novo = Math.Max(15000, Math.Min(110000, novo)) / 1000 * 1000;
        cfg.Set("tv.wifiAprendido", novo.ToString()); cfg.Salvar();
    }

    public static int BitrateAuto(int altura, int fps, bool fora)
    {
        if (fora) return altura >= 2160 ? 20000 : altura == 1440 ? 15000 : altura == 1080 ? 12000 : 8000;
        int base60 = altura >= 2160 ? 80000 : altura == 1440 ? 45000 : altura == 1080 ? 30000 : 15000;
        if (fps <= 30) return base60 / 2;
        if (fps <= 60) return base60;
        int v = (int)(base60 * (fps / 60.0) * 0.83);
        return Math.Min(v, 150000) / 1000 * 1000;
    }

    public static string Argumentos(string ip, string app, PlanoTx p, Config cfg)
    {
        Func<string, bool, bool> B = (k, d) => { string v = cfg.Get("tv." + k); return v == "" ? d : v == "1"; };
        // v31: os valores do config.ini que entram na linha de comando do receptor só podem ter letras, números, ponto e
        // traço (ex.: "5.1-surround", "H.264"). Qualquer outra coisa (arquivo mexido) vira o padrão, e não um comando a mais
        Func<string, string, string> G = (k, d) => { string v = cfg.Get("tv." + k); return v == "" || !Regex.IsMatch(v, @"^[A-Za-z0-9.-]{1,24}$") ? d : v; };
        var a = new StringBuilder();
        a.AppendFormat("stream \"{0}\" \"{1}\" --resolution {2}x{3} --fps {4} --bitrate {5}", Util.IpLimpo(ip) ?? "0.0.0.0", (app ?? "Desktop").Replace("\"", ""), p.Largura, p.Altura, p.Fps, p.Kbps);
        a.Append(" --display-mode " + G("exibicao", "fullscreen"));
        // V-Sync ligado: imagem sem rasgos na TV. Ritmo do quadro no Wi-Fi: segura um quadro para a imagem
        // andar lisinha mesmo quando o Wi-Fi atrasa um pacote
        // ritmo do quadro desligado por padrão (v21): medido no PC da TV, ele segurava ~7-10 ms de fila e descartava
        // até 40% dos quadros que chegaram ("perdidos por jitter") — a tela mostrava 20 de 44 FPS. O Wi-Fi não perdia nada.
        // V-Sync desligada por padrão (v24), medido no PC da TV (RX 580, TV 120 Hz): com V-Sync, 60 FPS numa TV de 120 Hz
        // mostravam só ~20 FPS (39% descartados) e a fila era de 6-9 ms; sem V-Sync tudo que chega aparece e a fila é ~0 ms
        bool vsync = B("vsync2", false), ritmo = B("ritmo2", false);
        bool mouseRemoto = B("mouseRemoto", false), yuv444 = B("yuv444", false);
        // fora de casa = trabalho remoto: imagem suave na internet, mouse de área de trabalho
        // e cores 4:4:4 (texto mais nítido) quando a placa do PC Forte suportar
        // v31: de fora o mouse de área de trabalho e as cores 4:4:4 seguem as Configurações (padrão: mouse de área de
        // trabalho; 4:4:4 só com internet de 25 Mbps ou mais, senão a taxa vai para os 60 FPS lisos dos jogos)
        if (p.Fora) { vsync = true; ritmo = true; mouseRemoto = B("mouseRemoto", true); yuv444 = B("yuv444", p.Kbps >= 25000); }
        // perfil Baixa latência: sem esperar a TV (V-Sync) e sem segurar quadro (ritmo): resposta mais rápida,
        // pode aparecer algum rasgo na imagem. Qualidade máxima: imagem lisa, segura um quadro
        else if (G("perfil", "auto") == "latencia") { vsync = false; ritmo = false; }
        else if (G("perfil", "auto") == "qualidade") { vsync = true; }
        // nunca V-Sync com o FPS abaixo dos Hz da tela (ex.: 60 numa TV de 120 Hz): é o que derrubava para 20 FPS
        if (vsync && p.Fps < Tela.MaxHz() - 1) vsync = false;
        a.Append(vsync ? " --vsync" : " --no-vsync");
        a.Append(vsync && ritmo ? " --frame-pacing" : " --no-frame-pacing");
        a.Append(B("hdr", false) ? " --hdr" : " --no-hdr");
        a.Append(" --audio-config " + G("audio", "stereo"));
        // som: o motor grava direto do alto-falante que o PC Forte já usa (o mesmo que os jogos abertos usam), então
        // tudo que toca lá sai aqui na TV. Silenciar lá troca para um alto-falante virtual, e jogo que já estava aberto
        // continua no fone antigo: a TV fica muda. Por isso o padrão agora é não silenciar
        a.Append(B("silenciarHost2", false) ? " --no-audio-on-host" : " --audio-on-host");
        a.Append(B("mudoSemFoco", false) ? " --mute-on-focus-loss" : " --no-mute-on-focus-loss");
        a.Append(B("otimizarJogo", true) ? " --game-optimization" : " --no-game-optimization");
        a.Append(B("sairDepois", false) ? " --quit-after" : " --no-quit-after");
        a.Append(mouseRemoto ? " --absolute-mouse" : " --no-absolute-mouse");
        a.Append(" --capture-system-keys " + (B("capturarTeclas", true) ? G("capturarQuando", "fullscreen") : "never"));
        a.Append(B("trackpad", false) ? " --touchscreen-trackpad" : " --no-touchscreen-trackpad");
        a.Append(B("trocarMouse", false) ? " --mouse-buttons-swap" : " --no-mouse-buttons-swap");
        a.Append(B("inverterRolagem", false) ? " --reverse-scroll-direction" : " --no-reverse-scroll-direction");
        a.Append(B("trocarAB", false) ? " --swap-gamepad-buttons" : " --no-swap-gamepad-buttons");
        a.Append(B("multiControle", true) ? " --multi-controller" : " --no-multi-controller");
        a.Append(B("controleFundo", false) ? " --background-gamepad" : " --no-background-gamepad");
        a.Append(" --video-decoder " + G("decodificador", "auto"));
        a.Append(" --video-codec " + G("codec", "auto"));
        // v31: o Tailscale carrega pacotes de no máximo 1280 bytes; o receptor trata o endereço 100.x como rede de casa e mandava
        // pacotes de vídeo de ~1400 bytes, que a rede quebrava em dois pedaços (perder qualquer um perdia o pacote inteiro).
        // Com 1184 cada pacote de vídeo cabe inteiro: menos perdas e engasgos de fora
        if (Util.Tailscale(ip)) a.Append(" --packet-size 1184");
        a.Append(yuv444 ? " --yuv444" : " --no-yuv444");
        a.Append(B("manterTela", true) ? " --keep-awake" : " --no-keep-awake");
        a.Append(B("stats", false) ? " --performance-overlay" : " --no-performance-overlay");
        return a.ToString();
    }

    // ---------------- Configurações ----------------
    void MostrarConfig()
    {
        config = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Fundo };
        var grade = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Fundo };
        grade.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); grade.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var esq = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };
        var dir = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };
        grade.Controls.Add(esq, 0, 0); grade.Controls.Add(dir, 1, 0);
        config.Controls.Add(grade);
        int largura = Math.Max(380, (ClientSize.Width - 60) / 2);
        config.Resize += delegate { int w = Math.Max(380, (config.ClientSize.Width - 60) / 2); foreach (Control s in esq.Controls.Cast<Control>().Concat(dir.Controls.Cast<Control>())) s.Width = w; };

        int hz = Tela.MaxHz();
        bool wifi = Util.WifiAgora();

        // Configurações Básicas
        var s1 = Secao(esq, "Configurações Básicas", largura);
        Rotulo(s1, "Resolução e FPS", 11f, Color.White);
        Rotulo(s1, "Valores muito altos para o seu PC ou rede podem causar atraso, engasgos ou erros. Esta TV aceita até " + hz + " Hz" + (wifi ? " · conectado pelo Wi-Fi" : " · conectado pelo cabo") + ".", 8.5f, Color.FromArgb(190, 190, 190));
        Rotulo(s1, "Perfil", 10f, Color.White);
        var lp = new FlowLayoutPanel { AutoSize = true }; s1.Controls.Add(lp);
        var cPerfil = Combo(lp, "perfil", new[] { "auto|Automático (Recomendado)", "qualidade|Qualidade máxima (60 FPS, imagem mais limpa)", "equilibrado|Equilibrado", "latencia|Baixa latência (120 FPS, sem V-Sync)" }, "auto", 360);
        Rotulo(s1, "Automático e Equilibrado: no Wi-Fi a taxa vem da velocidade medida e se ajusta depois de cada jogo; 120 FPS só quando sobra taxa para a imagem ficar nítida.", 8.5f, Color.FromArgb(190, 190, 190));
        var linha = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        var cRes = Combo(linha, "res", new[] { "auto|Automático (Quad HD 1440p)", "720|720p", "1080|1080p", "1440|1440p", "2160|4K" }, "auto", 210);
        var cFps = Combo(linha, "fps", new[] { "auto|Automático (120)", "30|30 FPS", "60|60 FPS", "90|90 FPS", "120|120 FPS", "144|144 FPS" }, "auto", 210);
        s1.Controls.Add(linha);
        var lBit = Rotulo(s1, "", 10f, Color.White);
        Rotulo(s1, "Diminua a taxa de bits em conexões mais lentas. Aumente para melhorar a imagem.", 8.5f, Color.FromArgb(190, 190, 190));
        var trilha = new TrackBar { Minimum = 1, Maximum = B("desbloquear", false) ? 500 : 150, TickStyle = TickStyle.None, Width = 440, BackColor = Fundo };
        var bAuto = new Button { Text = "Automático", FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(70, 70, 70), AutoSize = true };
        bAuto.FlatAppearance.BorderSize = 0;
        var linhaBit = new FlowLayoutPanel { AutoSize = true }; linhaBit.Controls.Add(trilha); linhaBit.Controls.Add(bAuto);
        s1.Controls.Add(linhaBit);
        Action atualizarBit = () =>
        {
            var p = Resolver("192.168.0.1", cfg, hz, wifi);
            int v = p.Kbps / 1000;
            trilha.Value = Math.Max(trilha.Minimum, Math.Min(trilha.Maximum, v));
            lBit.Text = "Taxa de bits de vídeo: " + v + " Mbps" + (G("bitrate", "auto") == "auto" ? " (automático para " + p.Altura + "p " + p.Fps + " FPS" + (wifi ? " no Wi-Fi" : "") + ")" : "") + (p.Aviso != "" ? "  ·  " + p.Aviso : "");
        };
        bool mexendo = false;
        trilha.Scroll += delegate { mexendo = true; cfg.Set("tv.bitrate", (trilha.Value * 1000).ToString()); atualizarBit(); mexendo = false; };
        bAuto.Click += delegate { cfg.Set("tv.bitrate", "auto"); cfg.Salvar(); atualizarBit(); };
        cRes.SelectedIndexChanged += delegate { if (!mexendo) atualizarBit(); };
        cFps.SelectedIndexChanged += delegate { if (!mexendo) atualizarBit(); };
        cPerfil.SelectedIndexChanged += delegate { if (!mexendo) atualizarBit(); };
        atualizarBit();
        Rotulo(s1, "Modo de exibição", 10f, Color.White);
        var lm = new FlowLayoutPanel { AutoSize = true }; s1.Controls.Add(lm);
        Combo(lm, "exibicao", new[] { "fullscreen|Tela cheia (Recomendado)", "borderless|Janela sem bordas", "windowed|Janela" }, "fullscreen", 230);
        var l2 = new FlowLayoutPanel { AutoSize = true }; s1.Controls.Add(l2);
        Check(l2, "vsync2", "Sincronização vertical (V-Sync: tira rasgos, mas nesta TV descartava quadros e somava atraso)", false);
        Check(l2, "ritmo2", "Ritmo do quadro (segura quadros: mais atraso, pode descartar quadros)", false);
        Check(s1, "hdr", "Habilitar HDR", false);
        Rotulo(s1, "Sincronização vertical: imagem sem rasgos na TV. Ritmo do quadro: deixe desligado (ligado ele segura e descarta quadros).", 8.5f, Color.FromArgb(190, 190, 190));

        // Estatísticas: o que o receptor mediu de verdade nas últimas transmissões
        var sE = Secao(esq, "Estatísticas das últimas transmissões (medidas neste PC)", largura);
        var hist = cfg.Get("tv.historico").Split(new[] { '¦' }, StringSplitOptions.RemoveEmptyEntries);
        if (hist.Length == 0) Rotulo(sE, "Nenhuma ainda. Jogue e volte aqui: aparecem os FPS recebidos e mostrados, perdas, latência de cada etapa e qual é o gargalo.", 8.5f, Color.FromArgb(190, 190, 190));
        foreach (var h in hist.Take(5)) Rotulo(sE, h.Replace(" | ", "\n"), 8.5f, Color.White);
        var bMedir = new Button { Text = "Medir o Wi-Fi até o PC Forte agora", FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(70, 70, 70), AutoSize = true };
        bMedir.FlatAppearance.BorderSize = 0;
        var lMed = Rotulo(sE, Medicao != null ? "Último teste: " + Medicao : "", 9f, Color.White);
        bMedir.Click += delegate
        {
            var forte = lista.Where(x => x.Online && !Util.Tailscale(x.Ip)).OrderByDescending(x => x.Ultimo).FirstOrDefault();
            if (forte == null) { lMed.Text = "Nenhum PC Forte da rede de casa online."; return; }
            lMed.Text = "Medindo até " + forte.Nome + "..."; bMedir.Enabled = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var r = TesteRede.Medir(forte.Ip, 160, 1500);
                if (r != null) Medicao = r;
                try { BeginInvoke((Action)(() => { bMedir.Enabled = true; lMed.Text = r != null ? "Teste até " + forte.Nome + ": " + r + ". Taxa de jogo segura: ~" + (int)(r.Mbps * (r.Perda < 1 ? 0.75 : 0.6)) + " Mbps" : "O PC Forte não respondeu. Se você mediu várias vezes seguidas, espere 1 minuto (o PC Forte aceita no máximo 4 testes por minuto). Senão, confira se o TELAR está aberto lá."; })); } catch { }
            });
        };
        sE.Controls.Add(bMedir);

        // Áudio
        var s2 = Secao(esq, "Configurações de Áudio", largura);
        Rotulo(s2, "Configurações de áudio", 10f, Color.White);
        var la = new FlowLayoutPanel { AutoSize = true }; s2.Controls.Add(la);
        Combo(la, "audio", new[] { "stereo|Estéreo", "5.1-surround|Surround 5.1", "7.1-surround|Surround 7.1" }, "stereo", 200);
        Check(s2, "silenciarHost2", "Silenciar o PC Forte durante o streaming (jogo que já estava aberto pode ficar sem som na TV)", false);
        Check(s2, "microfone", "Enviar o microfone deste PC (fone) para o PC Forte. No Discord de lá, escolha o microfone \"Steam Streaming Microphone\"", true);
        Check(s2, "micBluetooth", "Usar mesmo o microfone de fone Bluetooth (o som do fone fica mono e abafado enquanto o microfone estiver aberto: é o Windows)", false);
        Check(s2, "mudoSemFoco", "Silenciar o áudio quando o TELAR não é a janela ativa", false);

        // Host
        var s3 = Secao(esq, "Configurações do PC Forte", largura);
        Check(s3, "otimizarJogo", "Otimize as configurações do jogo para streaming", true);
        Check(s3, "sairDepois", "Feche o app no PC Forte depois de encerrar a transmissão", false);

        // Interface
        var s4 = Secao(esq, "Configurações da interface", largura);
        Check(s4, "manterTela", "Mantenha a tela ativa durante a transmissão", true);
        Check(s4, "stats", "Mostrar estatísticas de desempenho durante o streaming", false);

        // Entrada
        var s5 = Secao(dir, "Configurações de Entrada", largura);
        Check(s5, "mouseRemoto", "Otimize o mouse para área de trabalho remota em vez de jogos", false);
        var lc = new FlowLayoutPanel { AutoSize = true }; s5.Controls.Add(lc);
        Check(lc, "capturarTeclas", "Capturar atalhos de teclado do sistema", true);
        Combo(lc, "capturarQuando", new[] { "fullscreen|Em tela cheia", "always|Sempre" }, "fullscreen", 150);
        Check(s5, "trackpad", "Use a tela sensível ao toque como um trackpad virtual", false);
        Check(s5, "trocarMouse", "Troque os botões esquerdo e direito do mouse", false);
        Check(s5, "inverterRolagem", "Inverter a direção de rolagem do mouse", false);

        // Controle
        var s6 = Secao(dir, "Configurações do Controle", largura);
        Check(s6, "trocarAB", "Troque os botões do controle A/B e X/Y", false);
        Check(s6, "multiControle", "Vários controles (cada um vira um jogador)", true);
        Check(s6, "controleFundo", "Processe a entrada do controle quando o TELAR estiver em segundo plano", false);

        // Avançadas
        var s7 = Secao(dir, "Configurações Avançadas", largura);
        Rotulo(s7, "Decodificador de vídeo", 10f, Color.White);
        var ld = new FlowLayoutPanel { AutoSize = true }; s7.Controls.Add(ld);
        Combo(ld, "decodificador", new[] { "auto|Automático (Recomendado)", "hardware|Forçar decodificação por hardware", "software|Forçar decodificação por software" }, "auto", 290);
        Rotulo(s7, "Codec de vídeo", 10f, Color.White);
        var lco = new FlowLayoutPanel { AutoSize = true }; s7.Controls.Add(lco);
        Combo(lco, "codec", new[] { "auto|Automático (Recomendado)", "H.264|H.264", "HEVC|HEVC (H.265)", "AV1|AV1" }, "auto", 290);
        Check(s7, "yuv444", "Habilitar YUV 4:4:4", false);
        var cDes = Check(s7, "desbloquear", "Desbloqueie o limite de taxa de bits (Experimental)", false);
        cDes.CheckedChanged += delegate { trilha.Maximum = cDes.Checked ? 500 : 150; atualizarBit(); };
        Check(s7, "procurar", "Encontre PCs automaticamente na rede (Recomendado)", true);
        Check(s7, "foraAuto", "Fora de casa (Tailscale) usar modo trabalho: resolução desta tela, 60 FPS, mouse de área de trabalho e texto nítido", true);

        AbrirPagina(config, "Configurações");
    }

    FlowLayoutPanel Secao(FlowLayoutPanel coluna, string nome, int largura)
    {
        coluna.Controls.Add(new Label { Text = nome, ForeColor = Cores.Laranja, AutoSize = true, Margin = new Padding(4, 12, 0, 4), Font = new Font("Segoe UI", 10f) });
        var s = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = largura, MinimumSize = new Size(largura, 0), Padding = new Padding(10), Margin = new Padding(4, 0, 4, 4), BackColor = Color.FromArgb(56, 56, 56) };
        coluna.Controls.Add(s);
        return s;
    }

    Label Rotulo(Control pai, string t, float tam, Color cor)
    {
        var l = new Label { Text = t, ForeColor = cor, Font = new Font("Segoe UI", tam), AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 4, 0, 2) };
        pai.Controls.Add(l); return l;
    }

    CheckBox Check(Control pai, string chave, string texto, bool padrao)
    {
        var c = new CheckBox { Text = texto, AutoSize = true, Checked = B(chave, padrao), ForeColor = Color.White, Margin = new Padding(0, 6, 12, 6) };
        c.CheckedChanged += delegate { cfg.Set("tv." + chave, c.Checked ? "1" : "0"); cfg.Salvar(); };
        pai.Controls.Add(c); return c;
    }

    ComboBox Combo(Control pai, string chave, string[] itens, string padrao, int largura)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(70, 70, 70), ForeColor = Color.White, Width = largura, Margin = new Padding(0, 2, 8, 2) };
        var valores = itens.Select(i => i.Split('|')[0]).ToList();
        foreach (var i in itens) c.Items.Add(i.Split('|')[1]);
        int idx = valores.IndexOf(G(chave, padrao)); c.SelectedIndex = idx < 0 ? 0 : idx;
        c.SelectedIndexChanged += delegate { cfg.Set("tv." + chave, valores[c.SelectedIndex]); cfg.Salvar(); };
        pai.Controls.Add(c); return c;
    }

    // ---------------- pequenos diálogos ----------------
    string Perguntar(string titulo, string texto)
    {
        var f = new Form { Text = titulo, BackColor = Fundo, ForeColor = Color.White, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(440, 200), Font = Font };
        f.Controls.Add(new Label { Text = texto, Bounds = new Rectangle(20, 16, 400, 60), ForeColor = Color.FromArgb(210, 210, 210) });
        var t = new TextBox { Bounds = new Rectangle(20, 84, 400, 30), BackColor = Color.FromArgb(70, 70, 70), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 13f) };
        var ok = new Button { Text = "Adicionar", DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Barra, ForeColor = Color.White, Bounds = new Rectangle(20, 140, 400, 40) };
        ok.FlatAppearance.BorderSize = 0;
        f.Controls.Add(t); f.Controls.Add(ok); f.AcceptButton = ok;
        return f.ShowDialog(this) == DialogResult.OK ? t.Text : null;
    }

    void Ajuda()
    {
        MessageBox.Show(this,
            "Como usar o TELAR na TV:\n\n" +
            "1. Instale o TELAR no PC Forte (opção PC Forte). Ele fica ligado perto do relógio e abre sozinho com o Windows.\n" +
            "2. Aqui o PC Forte aparece sozinho em Encontrados, com o status Online ou Offline. Se não aparecer, digite o IP dele lá em cima.\n" +
            "3. Clique no PC Forte: conecta sozinho, sem código, e abre a tela inteira dele.\n\n" +
            "Qualidade automática: Quad HD 1440p a 120 FPS (no Wi-Fi use a rede 5 GHz). Ao fechar, o TELAR mostra a resolução e o FPS que chegaram aqui.\n\n" +
            "Durante o jogo: Ctrl+Alt+Shift+Q sai, Ctrl+Alt+Shift+S mostra as estatísticas, Ctrl+Alt+Shift+Z solta o mouse.\n" +
            "Fora de casa (trabalho): instale o Tailscale nos dois PCs e use o IP 100.x do PC Forte. Também conecta sozinho.",
            "Ajuda do TELAR");
    }
}
