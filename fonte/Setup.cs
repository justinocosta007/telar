// TELAR-Setup - instalador único. Leva dentro dele o TELAR, o motor do PC Forte e o receptor do PC da TV.
// Compilado junto com Telar.cs (reaproveita caminhos, cores, Config e Instalacao).
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

static class Setup
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Directory.CreateDirectory(App.Pasta);
        // TELAR-Setup.exe --forte / --tv já começa a instalar sem perguntar
        string papel = args.Contains("--forte") ? "forte" : args.Contains("--tv") ? "tv" : "";
        // TELAR-Acesso-Remoto.exe (mesmo instalador com outro nome): o PC de um amigo que vai ser acessado
        // de outra cidade. Instala como PC Forte e, ao abrir, já liga o Tailscale e mostra o link para mandar.
        if (Path.GetFileName(Application.ExecutablePath).ToLowerInvariant().Contains("remoto") || args.Contains("--remoto"))
        {
            papel = "forte"; TelaSetup.Remoto = true;
        }
        Application.Run(new TelaSetup(papel));
        return 0;
    }
}

class TelaSetup : Janela
{
    readonly Button bForte, bTV;
    readonly Label lPasso;
    readonly TextBox log;
    public static bool Remoto;

    public TelaSetup(string papelDireto) : base("Instalar TELAR", 520, 430)
    {
        Rotulo("TELAR", 24, 16, 300, 20f, App.Texto, true);
        Rotulo("Qual PC é este?", 26, 62, 460, 10f, App.Apagado);
        bForte = Botao("PC Forte (sala)\nroda os jogos", 24, 96, 230, App.Casa, 96);
        bTV = Botao("PC da TV\nonde você joga", 266, 96, 230, App.Cinza, 96);
        bForte.Font = bTV.Font = new Font("Segoe UI Semibold", 11.5f);
        lPasso = Rotulo("", 26, 206, 470, 10f, App.Texto, true);
        log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = App.Cartao, ForeColor = App.Apagado, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9f), Bounds = new Rectangle(26, 238, 470, 172) };
        Controls.Add(log);
        bForte.Click += delegate { Comecar("forte"); };
        bTV.Click += delegate { Comecar("tv"); };
        if (papelDireto != "") Shown += delegate { Comecar(papelDireto); };
    }

    void Log(string m) { BeginInvoke((Action)(() => log.AppendText(m + "\r\n"))); }
    void Passo(string m) { BeginInvoke((Action)(() => lPasso.Text = m)); Log(m); }

    void Comecar(string papel)
    {
        bForte.Enabled = bTV.Enabled = false;
        new Thread(() =>
        {
            bool ok = Instalar(papel);
            BeginInvoke((Action)(() =>
            {
                lPasso.ForeColor = ok ? App.Ok : App.Ruim;
                lPasso.Text = ok ? "Pronto. O TELAR foi aberto." : "A instalação não terminou. Veja o motivo abaixo.";
                if (!ok) bForte.Enabled = bTV.Enabled = true;
            }));
        }) { IsBackground = true }.Start();
    }

    bool Instalar(string papel)
    {
        try
        {
            Passo("Fechando o TELAR, se estiver aberto...");
            foreach (var nome in new[] { "TELAR", "telar-cliente" })
                foreach (var p in Process.GetProcessesByName(nome)) try { p.Kill(); p.WaitForExit(5000); } catch { }

            string raizPF = Path.Combine(App.ProgramFiles, "TELAR");
            using (var s = typeof(Setup).Assembly.GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
            {
                Passo("Copiando o TELAR...");
                Extrair(zip, "telar/", App.PastaPrograma);
                Extrair(zip, "LICENCAS.txt", App.PastaPrograma);
                if (papel == "forte")
                {
                    Passo("Copiando o motor de transmissão...");
                    // v31: programas do Windows sempre pelo caminho completo (Sis). O instalador roda como administrador e
                    // costuma ser aberto da pasta Downloads: chamando só "sc", um "sc.exe" falso deixado ali rodaria no lugar
                    Util.RodarCodigo(Sis.Sc, "stop " + App.Servico, 20000);
                    for (int i = 0; i < 40 && Process.GetProcessesByName("sunshine").Length > 0; i++) Thread.Sleep(250);
                    Extrair(zip, "motor/", App.MotorDir);
                    Extrair(zip, "drivers/", Path.Combine(raizPF, "drivers"));
                    Extrair(zip, "LICENCAS.txt", raizPF);
                }
                // o receptor vai nos dois: o PC Forte também acessa outros PCs (ex.: o de um amigo pelo Tailscale)
                Passo("Copiando o receptor...");
                Extrair(zip, "cliente/", Path.Combine(App.PastaPrograma, "cliente"));
            }

            string telar = Path.Combine(App.PastaPrograma, "TELAR.exe");
            if (papel == "forte")
            {
                Passo("Ligando o motor (placa de vídeo, firewall, controle)...");
                // v31: o instalador diz, antes de ligar o motor, se este PC só recebe acesso remoto (TELAR-Acesso-Remoto.exe)
                // ou se é o PC Forte de casa. O ajuste do motor e a regra de quem entra sem perguntar dependem disso
                var marca = Config.Carregar(); marca.Set("forte.remoto", Remoto ? "1" : "0"); marca.Salvar();
                // v31: o resumo fica numa pasta onde só administrador grava (antes era na pasta temporária do usuário)
                try { File.Delete(Motor.ArqResumo); } catch { }
                try { File.Delete(Path.Combine(Path.GetTempPath(), "telar-motor.txt")); } catch { }
                int c = Util.RodarCodigo(telar, "--instalar-forte" + Motor.ArgConta(), 10 * 60 * 1000);
                try { if (File.Exists(Motor.ArqResumo)) foreach (var l in File.ReadAllLines(Motor.ArqResumo)) Log("  " + l); } catch { }
                if (c != 0) { Log("O motor não ligou (código " + c + ")."); return false; }
            }
            else
            {
                Util.RodarCodigo(Sis.Powercfg, "/setactive SCHEME_MIN", 10000);
                Log("  Plano de energia: Alto desempenho");
            }

            var cfg = Config.Carregar();
            cfg.Set("papel", papel);
            if (Remoto) cfg.Set("forte.ligarTailscale", "1");
            cfg.Salvar();
            Instalacao.Registrar();
            Log("  Atalhos criados na área de trabalho e no menu Iniciar");

            // abre o TELAR sem herdar o modo administrador do instalador
            Process.Start(Sis.Explorer, "\"" + telar + "\"");
            return true;
        }
        catch (Exception e)
        {
            Log("Erro: " + e.Message);
            return false;
        }
    }

    // copia do pacote todas as entradas que começam com o prefixo (ou o arquivo exato)
    // v31: (1) nenhum arquivo do pacote sai da pasta de destino (nome com "..\" é recusado);
    // (2) o instalador roda como administrador e a pasta do TELAR fica dentro da pasta do usuário, onde qualquer programa
    // grava: se alguma pasta do caminho for um atalho para outro lugar (junção), não copia nada por cima dela, senão um
    // programa comum conseguiria fazer o instalador escrever em pastas do sistema
    static void Extrair(ZipArchive zip, string prefixo, string destino)
    {
        string raiz = Path.GetFullPath(destino).TrimEnd('\\');
        foreach (var e in zip.Entries)
        {
            // o .NET Framework grava os caminhos do zip com "\"; aceita os dois
            string nome = e.FullName.Replace('\\', '/');
            string rel;
            if (prefixo.EndsWith("/"))
            {
                if (!nome.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase) || nome.EndsWith("/")) continue;
                rel = nome.Substring(prefixo.Length);
            }
            else
            {
                if (!string.Equals(nome, prefixo, StringComparison.OrdinalIgnoreCase)) continue;
                rel = Path.GetFileName(nome);
            }
            string alvo = Path.GetFullPath(Path.Combine(raiz, rel.Replace('/', '\\')));
            if (!alvo.StartsWith(raiz + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("O pacote do instalador tem um caminho inválido: " + e.FullName);
            for (string p = Path.GetDirectoryName(alvo); p != null && p.Length >= raiz.Length; p = Path.GetDirectoryName(p))
                if (Directory.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A pasta " + p + " é um atalho para outro lugar. Apague esse atalho e rode o instalador de novo.");
            Directory.CreateDirectory(Path.GetDirectoryName(alvo));
            // arquivo que é um atalho para outro arquivo: apaga o atalho em vez de escrever no que ele aponta
            if (File.Exists(alvo) && (File.GetAttributes(alvo) & FileAttributes.ReparsePoint) != 0) File.Delete(alvo);
            e.ExtractToFile(alvo, true);
        }
    }
}
