// TELAR - joga no PC da TV usando a força do PC Forte.
// Um único exe: no PC Forte cuida do motor de transmissão; no PC da TV escolhe a qualidade e abre o jogo.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("TELAR")]
[assembly: System.Reflection.AssemblyProduct("TELAR")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
// v31: as DLLs do Windows que o TELAR chama (iphlpapi, winmm, setupapi, wintrust...) só são carregadas da System32.
// Sem isso o Windows procura primeiro na pasta do próprio programa: uma DLL falsa deixada ao lado do TELAR-Setup.exe
// (na pasta Downloads) rodaria como administrador
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

static class App
{
    public const int Versao = 31;
    public const string SiteUrl = "https://justinocosta007.github.io/telar/";
    public static readonly string Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TELAR");
    public static readonly string PastaPrograma = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TELAR");
    public static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    // motor do PC Forte: fica em Program Files porque roda como serviço do Windows
    public static string MotorDir { get { return Path.Combine(ProgramFiles, "TELAR", "motor"); } }
    public static string MotorExe { get { return Path.Combine(MotorDir, "sunshine.exe"); } }
    public static string MotorConf { get { return Path.Combine(MotorDir, "config", "sunshine.conf"); } }
    public const string Servico = "TELARMotor";
    // receptor do PC da TV: fica junto do TELAR.exe
    public static string ClienteExe { get { return Path.Combine(PastaPrograma, "cliente", "telar-cliente.exe"); } }
    public static string TailscaleExe { get { return Path.Combine(ProgramFiles, "Tailscale", "tailscale.exe"); } }

    public static readonly Color Fundo = Color.FromArgb(20, 23, 27);
    public static readonly Color Cartao = Color.FromArgb(32, 36, 42);
    public static readonly Color Texto = Color.FromArgb(232, 235, 239);
    public static readonly Color Apagado = Color.FromArgb(148, 158, 170);
    public static readonly Color Casa = Color.FromArgb(14, 138, 118);
    public static readonly Color Fora = Color.FromArgb(84, 80, 214);
    public static readonly Color Cinza = Color.FromArgb(58, 64, 74);
    public static readonly Color Ok = Color.FromArgb(80, 200, 120);
    public static readonly Color Ruim = Color.FromArgb(240, 110, 100);

    // regras das conexões seguras (HTTPS) do TELAR inteiro
    public static void PrepararRede()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        // v31 (segurança): antes o TELAR aceitava QUALQUER certificado em QUALQUER site, inclusive na atualização automática
        // (alguém no meio do caminho podia entregar um TELAR falso). Agora só o motor deste PC (127.0.0.1:47990, certificado
        // próprio) passa sem conferência; o resto (GitHub, Tailscale) exige certificado válido de verdade.
        // E do motor só vale o certificado que está na pasta dele (Motor.CertificadoDoMotor): outro programa que ocupe a porta
        // 47990 com o motor parado não consegue se passar por ele para receber a senha interna.
        ServicePointManager.ServerCertificateValidationCallback = (s, cert, chain, erros) =>
        {
            if (erros == System.Net.Security.SslPolicyErrors.None) return true;
            var req = s as HttpWebRequest;
            return req != null && req.RequestUri.IsLoopback && req.RequestUri.Port == 47990 && Motor.CertificadoDoMotor(cert);
        };
    }

    [STAThread]
    static int Main(string[] args)
    {
        PrepararRede();
        Directory.CreateDirectory(Pasta);

        if (args.Length >= 1 && args[0] == "--instalar-forte") return Motor.InstalarForte();
        if (args.Length >= 1 && args[0] == "--desinstalar") return Instalacao.Desinstalar();
        if (args.Length >= 1 && args[0] == "--instalar-tela") return MonitorVirtual.InstalarComoAdmin();
        if (args.Length >= 1 && args[0] == "--seguranca") return Motor.AplicarSegurancaAdmin();
        if (args.Length >= 1 && args[0] == "--telas") { File.WriteAllText(Path.Combine(Path.GetTempPath(), "telar-telas.txt"), MonitorVirtual.Descrever()); return 0; }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // um erro inesperado não pode fechar o TELAR calado: anota em erros.txt e segue
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => AnotarErro(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => AnotarErro(e.ExceptionObject as Exception);
        if (Atualizacao.Verificar(args)) return 0;

        var cfg = Config.Carregar();
        if (cfg.Get("papel") == "") cfg.Set("papel", EscolherPapel.Perguntar());
        if (cfg.Get("papel") == "") return 0;
        cfg.Salvar();

        // PC Forte acessando outro PC (ex.: o PC de um amigo em outra cidade, pelo Tailscale)
        if (args.Contains("--acessar")) { Application.Run(new TelaTV(cfg)); return 0; }

        if (cfg.Get("papel") == "forte")
        {
            // só um TELAR do PC Forte por vez (ele abre sozinho quando o Windows liga e fica perto do relógio);
            // abrir de novo pelo atalho só traz a janela que já está aberta
            bool nova; var unica = new Mutex(true, "TELAR-PC-Forte-Janela", out nova);
            // aberto pelo botão "Procurar atualização": a versão antiga ainda está fechando, espera ela soltar
            if (!nova && args.Contains("--atualizado"))
                try { nova = unica.WaitOne(20000); } catch (AbandonedMutexException) { nova = true; }
            if (!nova)
            {
                if (!args.Contains("--minimizado"))
                    try { using (var ev = EventWaitHandle.OpenExisting(TelaForte.SinalMostrar)) ev.Set(); } catch { }
                return 0;
            }
            Application.Run(new TelaForte(cfg, args.Contains("--minimizado")));
            GC.KeepAlive(unica);
        }
        else Application.Run(new TelaTV(cfg));
        return 0;
    }

    // registro curto do que acontece com os pedidos de acesso (para achar problema no PC de um amigo)
    public static void Anotar(string m)
    {
        try
        {
            string arq = Path.Combine(Pasta, "acessos.txt");
            if (File.Exists(arq) && new FileInfo(arq).Length > 200000) File.Delete(arq);
            File.AppendAllText(arq, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + "\r\n");
        }
        catch { }
    }

    public static void AnotarErro(Exception e)
    {
        if (e == null) return;
        try { File.AppendAllText(Path.Combine(Pasta, "erros.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " v" + Versao + "  " + e + "\r\n\r\n"); } catch { }
    }
}

// v31: os programas do Windows são sempre chamados pelo caminho completo (C:\Windows\System32\...).
// Chamando só "netsh" ou "sc", o Windows procura primeiro na pasta de onde o TELAR (ou o instalador) foi aberto:
// um "sc.exe" falso em Downloads, ao lado do TELAR-Setup.exe, rodaria como administrador
static class Sis
{
    static string S(string nome) { return Path.Combine(Environment.SystemDirectory, nome); }
    public static string Sc { get { return S("sc.exe"); } }
    public static string Netsh { get { return S("netsh.exe"); } }
    public static string Powercfg { get { return S("powercfg.exe"); } }
    public static string Pnputil { get { return S("pnputil.exe"); } }
    public static string Cmd { get { return S("cmd.exe"); } }
    public static string Msiexec { get { return S("msiexec.exe"); } }
    public static string PowerShell { get { return S(@"WindowsPowerShell\v1.0\powershell.exe"); } }
    public static string Explorer { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); } }
}

// ---------------- configuração simples chave=valor ----------------
class Config
{
    readonly Dictionary<string, string> d = new Dictionary<string, string>();
    static string Arq { get { return Path.Combine(App.Pasta, "config.ini"); } }
    public static Config Carregar()
    {
        // outra janela do TELAR gravando neste instante: tenta de novo; se ainda assim não ler, segue com tudo no padrão
        try { return Ler(); }
        catch (IOException) { Thread.Sleep(80); try { return Ler(); } catch (IOException) { return new Config(); } }
    }
    static Config Ler()
    {
        var c = new Config();
        if (File.Exists(Arq))
            foreach (var l in File.ReadAllLines(Arq, Encoding.UTF8))
            {
                int i = l.IndexOf('=');
                if (i > 0) c.d[l.Substring(0, i)] = l.Substring(i + 1);
            }
        return c;
    }
    // v31: Get/Set com trava. A mesma cópia é usada pela janela e pelas tarefas em segundo plano ao mesmo tempo,
    // e o dicionário do .NET estraga (ou dá erro) quando um lê enquanto o outro escreve
    public string Get(string k) { lock (d) { string v; return d.TryGetValue(k, out v) ? v : ""; } }
    // a chave existe no arquivo, mesmo vazia?
    public bool Tem(string k) { lock (d) return d.ContainsKey(k); }
    readonly HashSet<string> mudou = new HashSet<string>();
    // v31: chave e valor nunca levam quebra de linha. O config.ini é uma linha por chave: um nome de PC vindo da rede com
    // uma quebra de linha dentro escrevia linhas novas no arquivo (ex.: "aceito.<endereço>=1", pulando o Aceitar)
    static string UmaLinha(string v)
    {
        if (v == null) return "";
        if (v.IndexOfAny(new[] { '\r', '\n', '\0', '\u2028', '\u2029', '\u0085' }) < 0) return v;
        return v.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ').Replace('\u0085', ' ');
    }
    public void Set(string k, string v)
    {
        k = UmaLinha(k).Replace("=", "").Trim();
        if (k == "") return;
        lock (d) { d[k] = UmaLinha(v); mudou.Add(k); }
    }
    // grava só o que esta cópia mudou por cima do arquivo atual: duas janelas do TELAR abertas
    // (PC Forte + Acessar outro PC) não apagam o que a outra salvou
    public void Salvar()
    {
        lock (typeof(Config))
        {
            // v31: uma janela de cada vez também entre os dois TELARs abertos (cada um é um programa separado)
            Mutex mx = null; bool meu = false;
            try { mx = new Mutex(false, "TELAR-config"); try { meu = mx.WaitOne(3000); } catch (AbandonedMutexException) { meu = true; } } catch { }
            try
            {
                // sem conseguir ler o arquivo atual não grava nada (gravar por cima apagaria o que as outras chaves tinham);
                // o que mudou continua guardado nesta cópia e vai na próxima vez
                Config atual;
                try { atual = Ler(); }
                catch (IOException) { Thread.Sleep(80); try { atual = Ler(); } catch (IOException e) { App.AnotarErro(e); return; } }
                string[] linhas;
                lock (d)
                {
                    foreach (var k in mudou) atual.d[k] = d[k];
                    foreach (var p in atual.d) if (!mudou.Contains(p.Key)) d[p.Key] = p.Value;
                    linhas = atual.d.Select(p => p.Key + "=" + p.Value).ToArray();
                }
                // v31: grava num arquivo ao lado e troca de uma vez: faltar luz no meio não deixa o config.ini pela metade
                string tmp = Arq + ".tmp";
                try
                {
                    File.WriteAllLines(tmp, linhas, Encoding.UTF8);
                    if (File.Exists(Arq)) File.Replace(tmp, Arq, null); else File.Move(tmp, Arq);
                }
                catch { File.WriteAllLines(Arq, linhas, Encoding.UTF8); try { File.Delete(tmp); } catch { } }
            }
            finally { if (mx != null) { if (meu) try { mx.ReleaseMutex(); } catch { } mx.Dispose(); } }
        }
    }
}

// ---------------- atalhos, registro em "Aplicativos instalados" e desinstalação ----------------
static class Instalacao
{
    static string AtalhoDesktop { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TELAR.lnk"); } }
    static string AtalhoMenu { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TELAR.lnk"); } }
    const string ChaveUninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TELAR";

    public static void Registrar()
    {
        string exe = Path.Combine(App.PastaPrograma, "TELAR.exe");
        Atalho(AtalhoDesktop, exe);
        Atalho(AtalhoMenu, exe);
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ChaveUninstall))
        {
            k.SetValue("DisplayName", "TELAR");
            k.SetValue("DisplayVersion", App.Versao.ToString());
            k.SetValue("Publisher", "TELAR");
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("InstallLocation", App.PastaPrograma);
            k.SetValue("UninstallString", "\"" + exe + "\" --desinstalar");
            k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            long bytes = 0;
            foreach (var pasta in new[] { App.PastaPrograma, Path.Combine(App.ProgramFiles, "TELAR") })
                if (Directory.Exists(pasta)) foreach (var f in Directory.GetFiles(pasta, "*", SearchOption.AllDirectories)) try { bytes += new FileInfo(f).Length; } catch { }
            k.SetValue("EstimatedSize", (int)(bytes / 1024), Microsoft.Win32.RegistryValueKind.DWord);
        }
    }

    // PC Forte: o TELAR abre minimizado quando o Windows liga, para aceitar o PC da TV sem ninguém mexer aqui
    public static void IniciarComWindows()
    {
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                k.SetValue("TELAR", "\"" + Path.Combine(App.PastaPrograma, "TELAR.exe") + "\" --minimizado");
        }
        catch { }
    }

    public static bool Admin
    {
        get { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
    }

    public static int Desinstalar()
    {
        Application.EnableVisualStyles();
        if (MessageBox.Show("Remover o TELAR deste PC?", "TELAR", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
        if (Directory.Exists(App.MotorDir) && !Admin)
        {
            // o motor é um serviço do Windows: removê-lo pede administrador
            try { using (var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--desinstalar") { UseShellExecute = true, Verb = "runas" })) p.WaitForExit(); }
            catch { }
            return 0;
        }
        Util.RodarCodigo(Sis.Sc, "stop " + App.Servico, 20000);
        Thread.Sleep(1500);
        Util.RodarCodigo(Sis.Sc, "delete " + App.Servico, 20000);
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall delete rule name=\"TELAR Motor\"", 20000);
        // v31: a regra do microfone (UDP 47700) também sai; antes ficava para sempre no firewall depois de remover o TELAR
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall delete rule name=\"TELAR Microfone\"", 20000);
        MonitorVirtual.Remover();
        foreach (var nome in new[] { "sunshine", "telar-cliente" })
            foreach (var p in Process.GetProcessesByName(nome)) try { p.Kill(); } catch { }
        try { Directory.Delete(Path.Combine(App.ProgramFiles, "TELAR"), true); } catch { }
        try { File.Delete(AtalhoDesktop); File.Delete(AtalhoMenu); } catch { }
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(ChaveUninstall, false); } catch { }
        try { Directory.Delete(App.Pasta, true); } catch { }
        // o próprio TELAR.exe está aberto: apaga a pasta depois que este processo sair
        // v31: cmd e timeout pelo caminho completo e partindo da System32 (o cmd procura primeiro na pasta atual, que podia ser
        // a do próprio TELAR, onde qualquer programa do usuário consegue gravar um "timeout.bat")
        Process.Start(new ProcessStartInfo(Sis.Cmd, "/c \"\"" + Path.Combine(Environment.SystemDirectory, "timeout.exe") + "\" /t 3 /nobreak >nul & rmdir /s /q \"" + App.PastaPrograma + "\"\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        MessageBox.Show("TELAR removido.", "TELAR");
        return 0;
    }

    static void Atalho(string lnk, string alvo)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        dynamic sh = Activator.CreateInstance(t);
        dynamic a = sh.CreateShortcut(lnk);
        a.TargetPath = alvo; a.WorkingDirectory = Path.GetDirectoryName(alvo); a.IconLocation = alvo + ",0";
        a.Description = "TELAR";
        a.Save();
    }
}

// ---------------- atualização automática pelo GitHub Pages ----------------
static class Atualizacao
{
    // baixa com tempo-limite: no começo do Windows a internet às vezes demora e o TELAR não pode ficar preso esperando
    class Cliente : WebClient
    {
        protected override WebRequest GetWebRequest(Uri u) { var r = base.GetWebRequest(u); r.Timeout = 15000; return r; }
    }

    // versão publicada no site agora; -1 sem internet
    public static int VersaoNoSite()
    {
        try
        {
            var wc = new Cliente(); wc.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            var mv = System.Text.RegularExpressions.Regex.Match(wc.DownloadString(App.SiteUrl + "version.json?t=" + DateTime.UtcNow.Ticks), "\"version\"\\s*:\\s*(\\d+)");
            return mv.Success ? int.Parse(mv.Groups[1].Value) : -1;
        }
        catch { return -1; }
    }

    // version.json: {"version": 2, "exe": "telar.exe"}
    // devolve true quando baixou a versão nova e já abriu ela (este processo deve sair)
    public static bool Verificar(string[] args)
    {
        string atual = Application.ExecutablePath;
        try { if (File.Exists(atual + ".old")) File.Delete(atual + ".old"); } catch { }
        try
        {
            var wc = new Cliente();
            wc.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            string json = wc.DownloadString(App.SiteUrl + "version.json?t=" + DateTime.UtcNow.Ticks);
            var mv = System.Text.RegularExpressions.Regex.Match(json, "\"version\"\\s*:\\s*(\\d+)");
            var me = System.Text.RegularExpressions.Regex.Match(json, "\"exe\"\\s*:\\s*\"([^\"]+)\"");
            if (!mv.Success || int.Parse(mv.Groups[1].Value) <= App.Versao) return false;
            // v31: só instala a versão nova se ela vier assinada pela sua chave de publicação (fica só no seu PC).
            // Sem isso, quem conseguisse mexer no site (ou na rede no meio do caminho) instalava um programa dele em todos os TELARs.
            var info = LerAssinatura(json);
            if (info == null || !AssinaturaOk(int.Parse(mv.Groups[1].Value), info[0], info[1], info[2]))
            { App.Anotar("atualização v" + mv.Groups[1].Value + " recusada: sem assinatura válida"); return false; }
            string nomeExe = me.Success ? me.Groups[1].Value : "telar.exe";
            if (!Regex.IsMatch(nomeExe, @"^[A-Za-z0-9_.-]+\.exe$")) return false;
            string novo = atual + ".new";
            wc.DownloadFile(App.SiteUrl + nomeExe + "?t=" + DateTime.UtcNow.Ticks, novo);
            if (new FileInfo(novo).Length < 20000 || !string.Equals(Sha256(novo), info[0], StringComparison.OrdinalIgnoreCase))
            { App.Anotar("atualização v" + mv.Groups[1].Value + " recusada: o arquivo baixado não bate com a assinatura"); File.Delete(novo); return false; }
            // o Windows deixa renomear um exe em uso; a cópia velha é apagada na próxima abertura
            File.Move(atual, atual + ".old");
            try { File.Move(novo, atual); }
            catch { File.Move(atual + ".old", atual); return false; }
            // abre a versão nova do mesmo jeito (ex.: minimizado perto do relógio quando veio do Windows)
            Process.Start(atual, string.Join(" ", args.Select(a => "\"" + a + "\"").ToArray()));
            return true;
        }
        catch { return false; }
    }

    // { sha256 do telar.exe, sha256 do instalador, assinatura } lidos do version.json; null se faltar
    public static string[] LerAssinatura(string json)
    {
        Func<string, string> C = k => { var m = Regex.Match(json ?? "", "\"" + k + "\"\\s*:\\s*\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : null; };
        string exe = C("sha256"), setup = C("setup_sha256"), sig = C("sig");
        return exe == null || sig == null ? null : new[] { exe, setup ?? "", sig };
    }

    // a assinatura cobre "TELAR|versão|sha256 do exe|sha256 do instalador", com a chave pública que vai dentro do TELAR
    public static bool AssinaturaOk(int versao, string exeSha, string setupSha, string sigB64)
    {
        try
        {
            if (string.IsNullOrEmpty(ChaveAtualizacao.Publica) || string.IsNullOrEmpty(sigB64)) return false;
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(ChaveAtualizacao.Publica);
                var dados = Encoding.UTF8.GetBytes("TELAR|" + versao + "|" + exeSha.ToLowerInvariant() + "|" + (setupSha ?? "").ToLowerInvariant());
                return rsa.VerifyData(dados, Convert.FromBase64String(sigB64), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }
        catch (Exception e) { App.AnotarErro(e); return false; }
    }

    public static string Sha256(string arq)
    {
        using (var f = File.OpenRead(arq)) return Sha256(f);
    }
    public static string Sha256(Stream f)
    {
        using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    // instalador completo (receptor que faltava): confere com o version.json assinado antes de rodar como administrador.
    // v31: recebe o arquivo já aberto e travado por quem chamou (BaixarReceptor), para o que foi conferido ser exatamente
    // o que vai rodar; e não aceita um instalador mais velho que este TELAR (versão antiga assinada servida de novo)
    public static bool InstaladorConfere(Stream arquivo)
    {
        try
        {
            var wc = new Cliente(); wc.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            string json = wc.DownloadString(App.SiteUrl + "version.json?t=" + DateTime.UtcNow.Ticks);
            var mv = Regex.Match(json, "\"version\"\\s*:\\s*(\\d+)");
            var info = LerAssinatura(json);
            int versao;
            return mv.Success && int.TryParse(mv.Groups[1].Value, out versao) && versao >= App.Versao
                && info != null && info[1] != "" && AssinaturaOk(versao, info[0], info[1], info[2])
                && string.Equals(Sha256(arquivo), info[1], StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

// ---------------- utilidades ----------------
static class Util
{
    public static string Rodar(string exe, string args, int timeoutMs) { return Rodar(exe, args, timeoutMs, null); }
    // v31: a saída é lida em segundo plano e o tempo-limite vale de verdade. Antes o TELAR esperava o programa fechar a saída
    // ANTES de começar a contar o tempo (um "tailscale status" travado prendia quem chamou para sempre) e ninguém lia a
    // saída de erros (com ela cheia, o programa chamado parava de vez). As linhas voltam separadas por "\n"
    public static string Rodar(string exe, string args, int timeoutMs, Encoding codificacao)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            if (codificacao != null) psi.StandardOutputEncoding = codificacao;
            var sb = new StringBuilder();
            var fimSaida = new ManualResetEvent(false); // sem "using": uma linha atrasada ainda pode chegar depois da volta
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data == null) fimSaida.Set(); else lock (sb) sb.Append(e.Data).Append('\n'); };
                p.ErrorDataReceived += delegate { };
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
                else fimSaida.WaitOne(2000); // o programa já saiu: espera o resto da saída chegar
            }
            lock (sb) return sb.ToString();
        }
        catch { return ""; }
    }
    public static int RodarCodigo(string exe, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -999; }
                return p.ExitCode;
            }
        }
        catch { return -998; }
    }
    public static string IpLocal()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var props = ni.GetIPProperties();
            if (props.GatewayAddresses.Count == 0) continue;
            foreach (var a in props.UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = a.Address.GetAddressBytes();
                if (b[0] == 169 || (b[0] == 100 && b[1] >= 64 && b[1] < 128)) continue;
                return a.Address.ToString();
            }
        }
        return "";
    }
    // a conexão de rede usada agora é Wi-Fi? (aí o TELAR escolhe uma qualidade mais leve e estável)
    public static bool WifiAgora()
    {
        try
        {
            string meu = IpLocal();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == meu))
                    return ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            }
        }
        catch { }
        return false;
    }

    // velocidade real do Wi-Fi agora, medida pelo Windows: { menor taxa de ligação em Mbps (recepção/envio), sinal em % }.
    // null quando não deu para ler (sem Wi-Fi ou outro idioma estranho)
    public static int[] WifiLigacao()
    {
        try
        {
            string txt = Rodar(Sis.Netsh, "wlan show interfaces", 5000, System.Text.Encoding.GetEncoding(850));
            int taxa = int.MaxValue, sinal = -1;
            foreach (var linha in txt.Split('\n'))
            {
                var m = Regex.Match(linha, @"\(Mbps\)\s*:\s*([\d.,]+)");
                if (m.Success) { double d; if (double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d > 0) taxa = Math.Min(taxa, (int)d); continue; }
                var s = Regex.Match(linha, @":\s*(\d{1,3})%\s*$");
                if (s.Success && sinal < 0) sinal = int.Parse(s.Groups[1].Value);
            }
            return taxa == int.MaxValue ? null : new[] { taxa, sinal };
        }
        catch { return null; }
    }

    // endereço da rede de casa (não é Tailscale nem internet)
    public static bool RedeDeCasa(string ip)
    {
        var b = Bytes(ip);
        return b != null && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168));
    }
    // endereço do Tailscale (100.64.0.0 a 100.127.255.255): só os seus aparelhos alcançam
    public static bool Tailscale(string ip)
    {
        var b = Bytes(ip);
        return b != null && b[0] == 100 && b[1] >= 64 && b[1] < 128;
    }
    // de onde o TELAR aceita conexão sozinho, sem código: rede de casa ou o seu Tailscale (nunca da internet aberta)
    public static bool Confiavel(string ip) { return RedeDeCasa(ip) || Tailscale(ip); }
    static byte[] Bytes(string ip)
    {
        if (ip == null) return null;
        ip = ip.Trim(); if (ip.StartsWith("::ffff:")) ip = ip.Substring(7);
        // v31: só a forma comum "a.b.c.d". O Windows também aceita "10.1" ou "0x0A.1.1.1", que passavam nas conferências
        // com um texto diferente do endereço de verdade
        if (!Regex.IsMatch(ip, @"^\d{1,3}(\.\d{1,3}){3}$")) return null;
        IPAddress a; if (!IPAddress.TryParse(ip, out a) || a.AddressFamily != AddressFamily.InterNetwork) return null;
        return a.GetAddressBytes();
    }
    // v31: o endereço IPv4 "limpo" (só números e pontos) ou null. Tudo que vem de fora (digitado, config.ini, --ip, rede)
    // passa por aqui antes de virar parte de uma linha de comando ou de um endereço de pedido
    public static string IpLimpo(string ip)
    {
        var b = Bytes(ip);
        return b == null ? null : b[0] + "." + b[1] + "." + b[2] + "." + b[3];
    }
    // v31: nome de PC que veio da rede (ou do config.ini): sem caracteres de controle nem os separadores que o TELAR usa
    // para guardar as listas, e com tamanho limitado. Um PC com nome malicioso não escreve mais nada fora do lugar dele
    public static string NomeLimpo(string nome, string padrao)
    {
        if (nome == null) return padrao;
        var sb = new StringBuilder();
        foreach (char c in nome)
        {
            if (sb.Length >= 48) break;
            bool ruim = char.IsControl(c) || c == '|' || c == ';' || c == '¦' || char.GetUnicodeCategory(c) == UnicodeCategory.Format
                || c == '\u2028' || c == '\u2029';
            sb.Append(ruim ? ' ' : c);
        }
        string r = sb.ToString().Trim();
        return r == "" ? padrao : r;
    }

    // o PC desse endereço está ligado? Na rede de casa pergunta direto à placa de rede dele (ARP),
    // que responde mesmo com o firewall do Windows bloqueando tudo. Fora da rede de casa não dá para saber.
    [DllImport("iphlpapi.dll")] static extern int SendARP(uint destino, uint origem, byte[] mac, ref int tamanho);
    public static bool Ligado(string ip)
    {
        var b = Bytes(ip);
        if (b == null || !RedeDeCasa(ip)) return false;
        try { var mac = new byte[6]; int t = 6; return SendARP(BitConverter.ToUInt32(b, 0), 0, mac, ref t) == 0; }
        catch { return false; }
    }
    // v31: a rede por onde chega este endereço está marcada como Pública no Windows (Wi-Fi de hotel, café, faculdade)?
    // true = pública; false = particular (de casa) ou de empresa; null = não deu para saber
    public static bool? RedePublica(string ip)
    {
        try
        {
            var b = Bytes(ip);
            if (b == null) return null;
            int placa = -1, comSaida = -1;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = ni.GetIPProperties();
                int indice;
                try { indice = p.GetIPv4Properties().Index; } catch { continue; }
                foreach (var u in p.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null) continue;
                    byte[] a = u.Address.GetAddressBytes(), m = u.IPv4Mask.GetAddressBytes();
                    if (m.All(x => x == 0)) continue;
                    bool mesma = true;
                    for (int i = 0; i < 4; i++) if ((a[i] & m[i]) != (b[i] & m[i])) mesma = false;
                    if (mesma) placa = indice; // o aparelho está na mesma rede desta placa
                }
                if (comSaida < 0 && p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) comSaida = indice;
            }
            // aparelho atrás de outro roteador da casa: vale a rede por onde este PC sai para a internet
            if (placa < 0) placa = comSaida;
            if (placa < 0) return null;
            using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT InterfaceIndex, NetworkCategory FROM MSFT_NetConnectionProfile"))
                foreach (ManagementObject o in q.Get())
                    if (Convert.ToInt32(o["InterfaceIndex"]) == placa) return Convert.ToInt32(o["NetworkCategory"]) == 0;
            return null;
        }
        catch { return null; }
    }
    // v31: a placa de rede (MAC) de um aparelho da rede de casa, ex.: "A4-5E-60-12-34-56"; "" se não respondeu
    // (aparelho desligado ou atrás de outro roteador)
    public static string Mac(string ip)
    {
        var b = Bytes(ip);
        if (b == null || !RedeDeCasa(ip)) return "";
        try
        {
            var mac = new byte[6]; int t = 6;
            if (SendARP(BitConverter.ToUInt32(b, 0), 0, mac, ref t) != 0 || t < 6 || mac.All(x => x == 0)) return "";
            return BitConverter.ToString(mac, 0, 6);
        }
        catch { return ""; }
    }

    // código usado na rede de casa: sai da identidade do motor do PC Forte, então os dois lados chegam
    // no mesmo número sem ninguém digitar nada. O PC Forte só aceita esse código de endereços da rede de casa.
    public static string CodigoDaRede(string idMotor)
    {
        using (var h = SHA256.Create())
        {
            var b = h.ComputeHash(Encoding.UTF8.GetBytes("TELAR-rede-de-casa|" + idMotor.Trim().ToUpperInvariant()));
            return (BitConverter.ToUInt32(b, 0) % 9000 + 1000).ToString();
        }
    }

    // nome e identidade do motor de um PC Forte (null se não respondeu)
    public static string[] InfoMotor(string ip, int timeoutMs)
    {
        try
        {
            ip = IpLimpo(ip);
            if (ip == null) return null;
            var req = (HttpWebRequest)WebRequest.Create("http://" + ip + ":47989/serverinfo");
            req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.Proxy = null;
            req.AllowAutoRedirect = false; // a resposta vem daquele endereço e de mais nenhum
            using (var r = req.GetResponse())
            using (var s = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
            {
                // v31: lê no máximo 64 mil letras (a resposta de verdade tem ~1 mil): um aparelho qualquer da rede respondendo
                // na porta do motor não consegue mais encher a memória deste PC, nem pôr o que quiser no nome mostrado e guardado
                var buf = new char[65536];
                string xml = new string(buf, 0, s.ReadBlock(buf, 0, buf.Length));
                var n = System.Text.RegularExpressions.Regex.Match(xml, "<hostname>([^<]*)</hostname>");
                var u = System.Text.RegularExpressions.Regex.Match(xml, "<uniqueid>([^<]*)</uniqueid>");
                // a identidade do motor só entra numa conta (CodigoDaRede), nunca é mostrada nem guardada: vai como veio
                return new[] { NomeLimpo(n.Success ? n.Groups[1].Value : ip, ip), u.Success ? u.Groups[1].Value : "" };
            }
        }
        catch { return null; }
    }

    static bool PortaAberta(string ip, int timeoutMs)
    {
        using (var c = new TcpClient())
        {
            try
            {
                var r = c.BeginConnect(ip, 47989, null, null);
                if (!r.AsyncWaitHandle.WaitOne(timeoutMs) || !c.Connected) return false;
                c.EndConnect(r); return true;
            }
            catch { return false; }
        }
    }

    // acha PCs Fortes com o TELAR ligado. completa = varre a rede de casa (/24) e os aparelhos do Tailscale;
    // senão confere só os endereços já conhecidos (bem leve, para não pesar no Wi-Fi nem no PC da TV).
    // devolve "ip|nome"
    public static List<string> ProcurarPCsForte(IEnumerable<string> conhecidos, bool completa)
    {
        var alvos = new List<string>(conhecidos);
        if (completa)
        {
            string meu = IpLocal();
            if (meu != "") { string b = meu.Substring(0, meu.LastIndexOf('.') + 1); for (int i = 1; i < 255; i++) if (b + i != meu) alvos.Add(b + i); }
            if (File.Exists(App.TailscaleExe))
            {
                string eu = IpTailscale();
                foreach (var l in Rodar(App.TailscaleExe, "status", 5000).Split('\n'))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(l, @"^\s*(100\.\d+\.\d+\.\d+)\s");
                    if (m.Success && m.Groups[1].Value != eu && !l.Contains("offline")) alvos.Add(m.Groups[1].Value);
                }
            }
        }
        var achados = new List<string>();
        // v31: só endereços de verdade, da rede de casa ou do Tailscale (a lista guardada no config.ini também passa por aqui)
        alvos = alvos.Select(IpLimpo).Where(a => a != null && Confiavel(a)).ToList();
        // poucos de cada vez: não abre centenas de conexões juntas
        System.Threading.Tasks.Parallel.ForEach(alvos.Distinct().ToList(), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 24 }, ip =>
        {
            if (!PortaAberta(ip, ip.StartsWith("100.") ? 1200 : 400)) return;
            var info = InfoMotor(ip, 2500);
            if (info != null) lock (achados) achados.Add(ip + "|" + info[0]);
        });
        return achados.OrderBy(a => a.StartsWith("100.") ? 1 : 0).ToList();
    }

    public static string IpTailscale()
    {
        if (!File.Exists(App.TailscaleExe)) return "";
        string o = Rodar(App.TailscaleExe, "ip -4", 5000).Trim();
        return o.StartsWith("100.") ? o.Split('\n')[0].Trim() : "";
    }

    // nome do aparelho no Tailscale ("justin2025"), pela lista do "tailscale status"
    public static string NomeTailscale(string ip)
    {
        if (!File.Exists(App.TailscaleExe)) return "";
        foreach (var l in Rodar(App.TailscaleExe, "status", 5000).Split('\n'))
        {
            var p = l.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && p[0] == ip) return NomeLimpo(p[1].ToUpperInvariant(), "");
        }
        return "";
    }

    // "tailscale ping" abre o caminho até o PC de lá e diz se ficou direto ou por um servidor intermediário (DERP)
    static readonly Dictionary<string, bool> intermediario = new Dictionary<string, bool>();
    public static void CaminhoTailscale(string ip)
    {
        ip = IpLimpo(ip);
        if (ip == null || !Tailscale(ip) || !File.Exists(App.TailscaleExe)) return;
        string o = Rodar(App.TailscaleExe, "ping -c 10 --timeout 2s " + ip, 25000);
        bool direto = System.Text.RegularExpressions.Regex.IsMatch(o, @"pong from .* via \d+\.\d+\.\d+\.\d+:\d+") || System.Text.RegularExpressions.Regex.IsMatch(o, @"pong from .* via \[");
        bool derp = o.Contains("via DERP");
        lock (intermediario) intermediario[ip] = derp && !direto;
        App.Anotar("caminho até " + ip + ": " + (direto ? "direto" : derp ? "servidor intermediário (DERP)" : "sem resposta") + " | " + o.Trim().Split('\n').Last().Trim());
    }
    public static bool TailscaleIntermediario(string ip) { lock (intermediario) { bool v; return intermediario.TryGetValue(ip, out v) && v; } }

    // os aparelhos do Tailscale agora (para achar o que acabou de entrar)
    public static List<string> IpsTailscale()
    {
        var r = new List<string>();
        if (!File.Exists(App.TailscaleExe)) return r;
        foreach (var l in Rodar(App.TailscaleExe, "status", 5000).Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(l, @"^\s*(100\.\d+\.\d+\.\d+)\s");
            if (m.Success) r.Add(m.Groups[1].Value);
        }
        return r;
    }

    // abre o TELAR que acessa outro PC (receptor), mesmo neste PC Forte
    public static void AbrirAcesso() { AbrirAcesso(""); }
    // com ip: já entra direto naquele PC (clique no cartão do PC de fora)
    public static void AbrirAcesso(string ip)
    {
        ip = IpLimpo(ip) ?? ""; // v31: só um endereço de verdade entra na linha de comando
        try { Process.Start(new ProcessStartInfo(Path.Combine(App.PastaPrograma, "TELAR.exe"), "--acessar" + (ip != "" ? " --ip " + ip : "")) { UseShellExecute = false }); }
        catch (Exception e) { App.AnotarErro(e); }
    }
}

// janela simples no estilo do TELAR, base das janelas de Convidar e de Aceitar
class JanelaSimples : Form
{
    public JanelaSimples(string titulo, int w, int h)
    {
        Text = titulo; Font = new Font("Segoe UI", 10f); BackColor = App.Fundo; ForeColor = App.Texto;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(w, h);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
    }
    protected Label Texto(string t, int x, int y, int w, int h, float tam, Color cor, bool negrito)
    {
        var l = new Label { Text = t, Bounds = new Rectangle(x, y, w, h), ForeColor = cor, Font = new Font(negrito ? "Segoe UI Semibold" : "Segoe UI", tam) };
        Controls.Add(l); return l;
    }
    protected Button Botao(string t, int x, int y, int w, Color fundo)
    {
        var b = new Button { Text = t, Bounds = new Rectangle(x, y, w, 36), FlatStyle = FlatStyle.Flat, BackColor = fundo, ForeColor = App.Texto, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0; Controls.Add(b); return b;
    }
}

// no PC de lá, igual ao AnyDesk: "JUSTIN2025 quer controlar este computador" - Aceitar / Recusar.
// Aceitou uma vez, fica valendo para sempre (não pergunta de novo).
class JanelaPedido : JanelaSimples
{
    public bool Aceitou;
    public JanelaPedido(string quem) : base("TELAR · Pedido de acesso", 520, 250)
    {
        TopMost = true;
        Texto("Pedido de acesso", 22, 16, 470, 34, 16f, App.Texto, false);
        Texto(quem + " quer controlar este computador.", 22, 62, 470, 26, 12f, Cores.Laranja, true);
        Texto("Acesso integral: ver a tela, ouvir o áudio, usar o teclado e o mouse e abrir programas, inclusive os de administrador.\n" +
              "Aceitando, ele pode entrar sempre que quiser, sem perguntar de novo.", 22, 96, 476, 80, 9.5f, App.Apagado, false);
        var bSim = Botao("Aceitar", 270, 192, 110, Cores.Verde);
        var bNao = Botao("Recusar", 390, 192, 110, App.Cinza);
        bSim.Click += delegate { Aceitou = true; Close(); };
        bNao.Click += delegate { Close(); };
        // v31: Enter e Esc RECUSAM, e o botão Aceitar só acende depois de 2 segundos. Esta janela aparece por cima de tudo
        // e pega o teclado: antes, quem estava digitando ou jogando apertava Enter e dava controle total do PC, para sempre,
        // sem nem ter lido o pedido
        AcceptButton = bNao; CancelButton = bNao;
        bSim.Enabled = false;
        var libera = new System.Windows.Forms.Timer { Interval = 2000 };
        libera.Tick += delegate { libera.Stop(); bSim.Enabled = true; };
        // ninguém respondeu em 2 minutos: recusa (o pedido do outro lado também já desistiu)
        var t = new System.Windows.Forms.Timer { Interval = 120000 };
        t.Tick += delegate { t.Stop(); Close(); };
        Shown += delegate { t.Start(); libera.Start(); try { System.Media.SystemSounds.Exclamation.Play(); } catch { } Activate(); ActiveControl = bNao; };
        FormClosed += delegate { t.Dispose(); libera.Dispose(); };
    }
}

// no seu PC, igual ao AnyDesk: Convidar -> código que aparece no TELAR da pessoa + nome -> Convidar.
// O código entra o PC dela na sua rede do Tailscale; depois ela clica em Aceitar e fica valendo para sempre.
class JanelaConvidar : JanelaSimples
{
    readonly TextBox tCodigo, tNome;
    readonly Label lStatus;
    readonly Button bConvidar;
    volatile bool fechou;

    public JanelaConvidar() : base("TELAR · Convidar", 600, 420)
    {
        Texto("Convidar", 22, 14, 400, 36, 17f, App.Texto, false);
        Texto("Digite o código que aparece no TELAR do computador da pessoa", 22, 62, 560, 22, 10f, App.Texto, false);
        tCodigo = new TextBox { Bounds = new Rectangle(22, 88, 556, 34), Font = new Font("Segoe UI", 15f), BackColor = App.Cartao, ForeColor = Cores.Laranja, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(tCodigo);
        Texto("Nome (para achar fácil depois)", 22, 134, 400, 22, 10f, App.Texto, false);
        tNome = new TextBox { Bounds = new Rectangle(22, 158, 556, 30), Font = new Font("Segoe UI", 11f), BackColor = App.Cartao, ForeColor = App.Texto, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(tNome);
        Texto("Perfil", 22, 202, 200, 22, 10f, App.Texto, true);
        var perfil = new ComboBox { Bounds = new Rectangle(22, 226, 556, 28), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = App.Cartao, ForeColor = App.Texto };
        perfil.Items.Add("Acesso integral"); perfil.SelectedIndex = 0; Controls.Add(perfil);
        Texto("Tela inteira, áudio, teclado, mouse e programas de administrador. Depois que a pessoa aceitar uma vez, você entra sempre que quiser.", 22, 260, 556, 40, 9f, App.Apagado, false);
        lStatus = Texto("", 22, 304, 556, 56, 9.5f, Cores.Laranja, false);
        bConvidar = Botao("Convidar", 438, 368, 140, Cores.Laranja);
        bConvidar.Click += delegate { if (entrou) { Util.AbrirAcesso(); Close(); } else Comecar(); };
        AcceptButton = bConvidar;
        FormClosed += delegate { fechou = true; };
    }
    volatile bool entrou;

    void Status(string s, Color cor) { if (fechou) return; try { BeginInvoke((Action)(() => { lStatus.Text = s; lStatus.ForeColor = cor; })); } catch { } }

    void Comecar()
    {
        string codigo = tCodigo.Text.Trim();
        if (codigo.Contains("/")) codigo = JanelaTailscale.CodigoDoLink(codigo);
        codigo = new string(codigo.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        string nome = Util.NomeLimpo(tNome.Text, "");
        if (codigo.Length < 8) { Status("Digite o código que aparece no TELAR do computador da pessoa (letras e números).", Cores.Vermelho); return; }
        if (Util.IpTailscale() == "")
        {
            Status("Primeiro ligue o acesso pela internet neste PC.", Cores.Laranja);
            using (var j = new JanelaTailscale()) j.ShowDialog(this);
            if (Util.IpTailscale() == "") { Status("Este PC ainda não está conectado pela internet. Tente de novo.", Cores.Vermelho); return; }
        }
        bConvidar.Enabled = false;
        var antes = Util.IpsTailscale();
        // o código é a entrada do PC dela na sua conta do Tailscale: abre no navegador, onde você já está logado
        try { Process.Start("https://login.tailscale.com/a/" + codigo); } catch { }
        Status("Abriu no navegador: clique em Connect (Conectar). Esperando o computador " + (nome != "" ? "de " + nome + " " : "") + "entrar...", Cores.Laranja);
        new Thread(() =>
        {
            for (int i = 0; i < 100 && !fechou; i++)
            {
                Thread.Sleep(3000);
                var novo = Util.IpsTailscale().FirstOrDefault(ip => !antes.Contains(ip));
                if (novo == null) continue;
                var cfg = Config.Carregar();
                if (nome != "") cfg.Set("apelido." + novo, nome);
                // já entra na lista de "Acessar outro PC" (aba Fora de casa)
                string pcs = cfg.Get("tv.pcs");
                if (!pcs.Contains(novo + "|")) cfg.Set("tv.pcs", (pcs == "" ? "" : pcs + ";") + novo + "|" + Util.NomeLimpo(nome != "" ? nome : Util.NomeTailscale(novo), novo) + "|0|1|0");
                cfg.Salvar();
                Status("Pronto! O computador " + (nome != "" ? "de " + nome + " " : "") + "entrou (" + novo + ").\nAgora: Acessar outro PC → Fora de casa → clique nele. Na primeira vez a pessoa clica em Aceitar lá.", Cores.Verde);
                entrou = true;
                try { BeginInvoke((Action)(() => { bConvidar.Text = "Acessar agora"; bConvidar.Enabled = true; })); } catch { }
                return;
            }
            Status("O computador não entrou. Confira o código (ele aparece no TELAR da pessoa, no cartão Pela internet) e se você clicou em Connect no navegador.", Cores.Vermelho);
            try { BeginInvoke((Action)(() => bConvidar.Enabled = true)); } catch { }
        }) { IsBackground = true }.Start();
    }
}

// Tailscale: rede privada que liga PCs de casas diferentes pela internet (só os aparelhos da sua conta).
// O TELAR baixa o instalador oficial, instala e mostra o link de entrar. O link pode ser aberto em
// qualquer PC: o amigo manda o link para o dono da conta, que entra e o PC do amigo passa a aparecer.
class JanelaTailscale : Form
{
    readonly Label lStatus = new Label { Dock = DockStyle.Top, Height = 92, Padding = new Padding(16, 14, 16, 0), ForeColor = App.Texto };
    // o código deste PC, grande, igual ao número do AnyDesk (é o final do link de entrar do Tailscale)
    readonly Label tLink = new Label { Visible = false, Font = new Font("Segoe UI", 26f), ForeColor = Cores.Laranja, TextAlign = ContentAlignment.MiddleCenter };
    string url = "";
    readonly Button bCopiar = new Button { Text = "Copiar código", Visible = false };
    readonly Button bAbrir = new Button { Text = "Este PC é meu: entrar", Visible = false };
    readonly Button bFechar = new Button { Text = "Fechar" };
    Process login;
    volatile bool fechou;

    public JanelaTailscale()
    {
        Text = "TELAR · Acesso pela internet (Tailscale)";
        Font = new Font("Segoe UI", 10f);
        BackColor = App.Fundo; ForeColor = App.Texto;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 230);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        tLink.SetBounds(16, 96, 528, 60);
        foreach (var b in new[] { bCopiar, bAbrir, bFechar }) { b.FlatStyle = FlatStyle.Flat; b.BackColor = App.Cinza; b.ForeColor = App.Texto; b.Height = 34; }
        bCopiar.SetBounds(16, 176, 150, 34); bAbrir.SetBounds(176, 176, 190, 34); bFechar.SetBounds(444, 176, 100, 34);
        bCopiar.BackColor = App.Fora;
        bCopiar.Click += delegate { try { Clipboard.SetText(tLink.Text.Replace(" ", "")); bCopiar.Text = "Copiado!"; } catch { } };
        bAbrir.Click += delegate { try { Process.Start(url); } catch { } };
        bFechar.Click += delegate { Close(); };
        Controls.AddRange(new Control[] { tLink, bCopiar, bAbrir, bFechar, lStatus });
        Shown += delegate { new Thread(Trabalhar) { IsBackground = true }.Start(); };
        FormClosed += delegate { fechou = true; try { if (login != null && !login.HasExited) login.Kill(); } catch { } };
    }

    void Status(string s) { if (fechou) return; try { BeginInvoke((Action)(() => lStatus.Text = s)); } catch { } }

    void Trabalhar()
    {
        try
        {
            if (!File.Exists(App.TailscaleExe))
            {
                Status("Baixando o Tailscale (site oficial)...");
                string arq = Path.Combine(Path.GetTempPath(), "telar-tailscale.msi");
                Baixar("https://pkgs.tailscale.com/stable/tailscale-setup-latest-" + (Environment.Is64BitOperatingSystem ? "amd64" : "x86") + ".msi", arq);
                // v31: o arquivo fica aberto (ninguém consegue trocar, apagar nem renomear) da conferência da assinatura até o fim
                // da instalação. Antes sobrava um instante entre conferir e instalar em que outro programa deste usuário podia
                // trocar o arquivo, e o pedido de administrador do Windows aparece em nome do "Windows Installer" de qualquer jeito
                using (new FileStream(arq, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!Assinatura.Confere(arq, "Tailscale Inc.")) { Status("O arquivo baixado não tem a assinatura da Tailscale. Não instalei. Tente de novo mais tarde."); return; }
                    Status("Instalando o Tailscale... (o Windows pede permissão: clique em Sim)");
                    using (var p = Process.Start(new ProcessStartInfo(Sis.Msiexec, "/i \"" + arq + "\" /quiet /norestart TS_UNATTENDEDMODE=always") { UseShellExecute = true, Verb = "runas" }))
                        if (p != null) p.WaitForExit();
                }
                for (int i = 0; i < 60 && !File.Exists(App.TailscaleExe); i++) Thread.Sleep(1000);
                if (!File.Exists(App.TailscaleExe)) { Status("O Tailscale não foi instalado. Clique de novo para tentar."); return; }
                Thread.Sleep(4000); // o serviço do Tailscale sobe logo depois
            }
            string ip = Util.IpTailscale();
            if (ip != "") { Pronto(ip); return; }

            Status("Pedindo o link para entrar no Tailscale...");
            for (int i = 0; i < 900 && !fechou; i++)
            {
                // logo depois de instalar o serviço ainda está subindo e o pedido falha: pede de novo
                if (login == null || login.HasExited) PedirLink();
                if (link == "")
                {
                    var m = System.Text.RegularExpressions.Regex.Match(Util.Rodar(App.TailscaleExe, "status", 5000), @"https://login\.tailscale\.com/\S+");
                    if (m.Success) MostrarLink(m.Value);
                }
                Thread.Sleep(2000);
                ip = Util.IpTailscale();
                if (ip != "") { Pronto(ip); return; }
            }
        }
        catch (Exception e) { App.AnotarErro(e); Status("Não deu certo: " + e.Message); }
    }

    void PedirLink()
    {
        try
        {
            var psi = new ProcessStartInfo(App.TailscaleExe, "up --unattended") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            login = Process.Start(psi);
            DataReceivedEventHandler ler = (s, e) =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(e.Data ?? "", @"https://login\.tailscale\.com/\S+");
                if (m.Success) MostrarLink(m.Value);
            };
            login.OutputDataReceived += ler; login.ErrorDataReceived += ler;
            login.BeginOutputReadLine(); login.BeginErrorReadLine();
        }
        catch (Exception e) { App.AnotarErro(e); }
    }

    volatile string link = "";

    void MostrarLink(string endereco)
    {
        if (fechou || endereco == link) return;
        link = endereco;
        string codigo = CodigoDoLink(endereco);
        try
        {
            BeginInvoke((Action)(() =>
            {
                url = endereco;
                lStatus.Text = "Código deste PC. Passe este código para quem vai acessar (WhatsApp ou telefone).\n" +
                    "Ele clica em Convidar no TELAR dele e digita o código. Depois aparece aqui: clique em Aceitar.";
                tLink.Text = Agrupar(codigo); tLink.Visible = bCopiar.Visible = bAbrir.Visible = true;
            }));
        }
        catch { }
    }

    // "https://login.tailscale.com/a/g9d39dae600062e02" -> "g9d39dae600062e02"
    public static string CodigoDoLink(string endereco) { return endereco.Substring(endereco.LastIndexOf('/') + 1).Trim(); }
    static string Agrupar(string c)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < c.Length; i++) { if (i > 0 && i % 4 == 0) sb.Append(' '); sb.Append(c[i]); }
        return sb.ToString();
    }

    void Pronto(string ip)
    {
        if (fechou) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                lStatus.Text = "Pronto: este PC está conectado pela internet (" + ip + ").\nQuando a pessoa pedir para controlar este PC pela primeira vez, aparece aqui: clique em Aceitar. Pode fechar.";
                lStatus.ForeColor = App.Ok; tLink.Visible = bCopiar.Visible = bAbrir.Visible = false;
            }));
        }
        catch { }
    }

    // baixa conferindo o certificado do site de verdade (o resto do TELAR aceita o certificado próprio do motor)
    static void Baixar(string url, string arq)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.ServerCertificateValidationCallback = (s, c, ch, e) => e == System.Net.Security.SslPolicyErrors.None;
        req.UserAgent = "TELAR"; req.Timeout = 60000;
        using (var r = req.GetResponse()) using (var i = r.GetResponseStream()) using (var o = File.Create(arq)) i.CopyTo(o);
    }

}

// v31: confere a assinatura digital de um arquivo do mesmo jeito que o Windows confere (WinVerifyTrust): o conteúdo do
// arquivo bate com a assinatura, o certificado vem de uma autoridade confiável, valia na data em que assinou (carimbo de
// tempo) e não foi revogado. A conferência antiga só lia o nome que estava no certificado: não via se o arquivo tinha sido
// mexido depois de assinado, aceitava certificado vencido e qualquer empresa com "Tailscale" no nome
static class Assinatura
{
    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public int cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public int dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile; public int dwStateAction; public IntPtr hWVTStateData, pwszURLReference; public int dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid acao, ref WINTRUST_DATA dados);

    // true só se o arquivo tem assinatura válida E quem assinou tem exatamente esse nome (ex.: "Tailscale Inc.")
    public static bool Confere(string arq, string assinante)
    {
        IntPtr pArq = IntPtr.Zero, pInfo = IntPtr.Zero;
        try
        {
            // WINTRUST_FILE_INFO: tamanho, caminho do arquivo, hFile e pgKnownSubject (os dois últimos vazios)
            int tam = 4 * IntPtr.Size;
            pArq = Marshal.StringToHGlobalUni(arq);
            pInfo = Marshal.AllocHGlobal(tam);
            for (int i = 0; i < tam; i++) Marshal.WriteByte(pInfo, i, 0);
            Marshal.WriteInt32(pInfo, 0, tam);
            Marshal.WriteIntPtr(pInfo, IntPtr.Size, pArq);
            var d = new WINTRUST_DATA();
            d.cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA));
            d.dwUIChoice = 2;           // sem janelas
            d.fdwRevocationChecks = 1;  // confere se o certificado foi revogado
            d.dwUnionChoice = 1;        // é um arquivo
            d.pFile = pInfo;
            d.dwProvFlags = 0x80;       // revogação da cadeia inteira, menos a raiz
            var acao = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // conferência padrão de assinatura de programas
            if (WinVerifyTrust(new IntPtr(-1), ref acao, ref d) != 0) return false;
            using (var c = new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(arq)))
                return string.Equals(c.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false), assinante, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
        finally
        {
            if (pInfo != IntPtr.Zero) Marshal.FreeHGlobal(pInfo);
            if (pArq != IntPtr.Zero) Marshal.FreeHGlobal(pArq);
        }
    }
}

// receptor do PC da TV: sempre aberto a partir da própria pasta, senão ele não entra no modo portátil
// (o portable.dat é procurado na pasta atual) e passa a guardar tudo no registro do Windows
// saídas de som deste PC (TV pelo HDMI, fone, caixa): lista e troca a saída padrão do Windows,
// que é onde o receptor toca o som do PC Forte
static class SaidaSom
{
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit)] struct PropVar { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr p2; }
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { int GetCount(out int c); int GetAt(int i, out PropKey k); int GetValue(ref PropKey k, out PropVar v); }
    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { int Activate(ref Guid id, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); int OpenPropertyStore(int acesso, out IPropertyStore ps); int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); int GetState(out int s); }
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection { int GetCount(out int n); int Item(int i, out IMMDevice d); }
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { int EnumAudioEndpoints(int fluxo, int estado, out IMMDeviceCollection c); int GetDefaultAudioEndpoint(int fluxo, int papel, out IMMDevice d); }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        int GetMixFormat(); int GetDeviceFormat(); int ResetDeviceFormat(); int SetDeviceFormat(); int GetProcessingPeriod(); int SetProcessingPeriod();
        int GetShareMode(); int SetShareMode(); int GetPropertyValue(); int SetPropertyValue();
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int papel);
    }
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyConfigClient { }

    // { id, nome, "1" se é a saída padrão agora }
    public static List<string[]> Listar() { return Listar(0); }
    // fluxo 0 = saídas (alto-falantes, fones), 1 = entradas (microfones)
    public static List<string[]> Listar(int fluxo)
    {
        var r = new List<string[]>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            string padrao = ""; IMMDevice dp;
            if (en.GetDefaultAudioEndpoint(fluxo, 1, out dp) == 0) dp.GetId(out padrao);
            IMMDeviceCollection col; en.EnumAudioEndpoints(fluxo, 1, out col);
            int n; col.GetCount(out n);
            var chave = new PropKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; col.Item(i, out d);
                string id; d.GetId(out id);
                IPropertyStore ps; d.OpenPropertyStore(0, out ps);
                PropVar v; ps.GetValue(ref chave, out v);
                string nome = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : id;
                // aparelho "pai" (por onde está ligado): USB\..., HDAUDIO\..., BTHHFENUM\... (Bluetooth)
                var chavePai = new PropKey { fmtid = new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), pid = 2 };
                PropVar vp; string pai = ps.GetValue(ref chavePai, out vp) == 0 && vp.vt == 31 ? Marshal.PtrToStringUni(vp.p) : "";
                r.Add(new[] { id, nome, id == padrao ? "1" : "0", pai ?? "" });
            }
        }
        catch (Exception e) { App.AnotarErro(e); }
        return r;
    }

    public static bool Usar(string id)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            for (int papel = 0; papel < 3; papel++) pc.SetDefaultEndpoint(id, papel);
            return true;
        }
        catch (Exception e) { App.AnotarErro(e); return false; }
    }
}

// microfone do PC da TV (o do fone ligado lá) chegando no PC Forte: o TELAR da TV grava o microfone padrão do Windows
// e manda pela rede (UDP 47700, som sem compressão: ~0,8 Mbps); o TELAR do PC Forte toca em
// "Alto-falantes (Steam Streaming Microphone)", que o Windows entrega como o microfone "Steam Streaming Microphone".
// No Discord do PC Forte: Microfone = Steam Streaming Microphone.
static class Microfone
{
    public const int Porta = 47700;
    const int Taxa = 48000, Bloco = 1920; // 20 ms de som mono 16 bits
    [StructLayout(LayoutKind.Sequential)] struct WaveFormat { public ushort tag, canais; public uint taxa, bytesPorSeg; public ushort alinhamento, bits, extra; }
    [StructLayout(LayoutKind.Sequential)] struct WaveHdr { public IntPtr dados; public uint tamanho, gravados; public IntPtr usuario; public uint flags, loops; public IntPtr prox, reservado; }
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint dev, ref WaveFormat f, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint dev, ref WaveFormat f, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int tam);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
    [DllImport("winmm.dll")] static extern int waveOutMessage(IntPtr dev, uint msg, IntPtr p1, IntPtr p2);
    const uint FEITO = 1;
    static readonly int TamHdr = Marshal.SizeOf(typeof(WaveHdr));
    static readonly int OffFlags = (int)Marshal.OffsetOf(typeof(WaveHdr), "flags");
    static readonly int OffGravados = (int)Marshal.OffsetOf(typeof(WaveHdr), "gravados");

    static WaveFormat Formato() { return new WaveFormat { tag = 1, canais = 1, taxa = Taxa, bytesPorSeg = Taxa * 2, alinhamento = 2, bits = 16 }; }

    static IntPtr NovoHdr()
    {
        var h = new WaveHdr { dados = Marshal.AllocHGlobal(Bloco), tamanho = Bloco };
        IntPtr p = Marshal.AllocHGlobal(TamHdr);
        Marshal.StructureToPtr(h, p, false);
        return p;
    }
    static void LiberarHdr(IntPtr p) { var h = (WaveHdr)Marshal.PtrToStructure(p, typeof(WaveHdr)); Marshal.FreeHGlobal(h.dados); Marshal.FreeHGlobal(p); }

    // ---- PC da TV: grava e envia enquanto 'continuar' for verdadeiro ----
    // microfone padrão é de fone Bluetooth (viva-voz)? Abrir ele faz o Windows trocar o fone para o modo de ligação:
    // som mono, abafado e mais baixo. Devolve o nome dele, ou "" se não é.
    public static string MicrofoneBluetooth()
    {
        var mic = SaidaSom.Listar(1).FirstOrDefault(s => s[2] == "1");
        if (mic == null) return "";
        string n = mic[1].ToLowerInvariant();
        return mic[3].ToUpperInvariant().Contains("BTH") || n.Contains("hands-free") || n.Contains("handsfree") || n.Contains("viva-voz") || n.Contains("viva voz") || n.Contains("mãos livres") || n.Contains("headset (") && n.Contains("bluetooth") ? mic[1] : "";
    }

    public static void Enviar(string ip, Func<bool> continuar)
    {
        var t = new Thread(() =>
        {
            IntPtr h = IntPtr.Zero; var hdrs = new List<IntPtr>();
            try
            {
                var f = Formato();
                if (waveInOpen(out h, 0xFFFFFFFF, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) { App.Anotar("microfone: não abriu o microfone deste PC"); return; }
                for (int i = 0; i < 6; i++) { var p = NovoHdr(); hdrs.Add(p); waveInPrepareHeader(h, p, TamHdr); waveInAddBuffer(h, p, TamHdr); }
                waveInStart(h);
                using (var udp = new UdpClient())
                {
                    udp.Connect(ip, Porta);
                    var pacote = new byte[4 + Bloco]; pacote[0] = (byte)'T'; pacote[1] = (byte)'M';
                    ushort seq = 0; int i2 = 0;
                    while (continuar())
                    {
                        IntPtr p = hdrs[i2];
                        if ((Marshal.ReadInt32(p, OffFlags) & FEITO) == 0) { Thread.Sleep(3); continue; }
                        int n = Marshal.ReadInt32(p, OffGravados);
                        var dados = ((WaveHdr)Marshal.PtrToStructure(p, typeof(WaveHdr))).dados;
                        if (n > 0)
                        {
                            pacote[2] = (byte)(seq >> 8); pacote[3] = (byte)seq; seq++;
                            Marshal.Copy(dados, pacote, 4, n);
                            try { udp.Send(pacote, 4 + n); } catch { }
                        }
                        waveInAddBuffer(h, p, TamHdr);
                        i2 = (i2 + 1) % hdrs.Count;
                    }
                }
            }
            catch (Exception e) { App.AnotarErro(e); }
            finally
            {
                if (h != IntPtr.Zero) { waveInReset(h); foreach (var p in hdrs) { waveInUnprepareHeader(h, p, TamHdr); LiberarHdr(p); } waveInClose(h); }
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "TELAR microfone" };
        t.Start();
    }

    // ---- PC Forte: recebe e toca no "microfone" virtual ----
    // número do dispositivo de saída antigo (waveOut) que é o Steam Streaming Microphone; -1 se não tem
    static int SaidaDoMicrofoneVirtual()
    {
        var alvo = SaidaSom.Listar().FirstOrDefault(s => s[1].Contains("Steam Streaming Microphone"));
        if (alvo == null) return -1;
        for (int i = 0; i < waveOutGetNumDevs(); i++)
        {
            IntPtr tam = Marshal.AllocHGlobal(8);
            try
            {
                Marshal.WriteInt64(tam, 0);
                if (waveOutMessage(new IntPtr(i), 0x812, tam, IntPtr.Zero) != 0) continue; // tamanho do id do aparelho
                int n = Marshal.ReadInt32(tam); if (n <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(n);
                try { if (waveOutMessage(new IntPtr(i), 0x811, buf, new IntPtr(n)) == 0 && string.Equals(Marshal.PtrToStringUni(buf), alvo[0], StringComparison.OrdinalIgnoreCase)) return i; }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { Marshal.FreeHGlobal(tam); }
        }
        return -1;
    }

    public static void Receber()
    {
        var t = new Thread(() =>
        {
            UdpClient udp;
            try { udp = new UdpClient(Porta); } catch (Exception e) { App.Anotar("microfone: porta " + Porta + " ocupada (" + e.Message + ")"); return; }
            udp.Client.ReceiveTimeout = 3000;
            DateTime conferiuTransmissao = DateTime.MinValue; bool transmitindo = false;
            IntPtr h = IntPtr.Zero; var livres = new Queue<IntPtr>(); var tocando = new List<IntPtr>();
            Action fechar = () =>
            {
                if (h == IntPtr.Zero) return;
                waveOutReset(h);
                foreach (var p in tocando.Concat(livres)) { waveOutUnprepareHeader(h, p, TamHdr); LiberarHdr(p); }
                tocando.Clear(); livres.Clear(); waveOutClose(h); h = IntPtr.Zero;
            };
            while (true)
            {
                byte[] d; IPEndPoint de = null;
                try { d = udp.Receive(ref de); }
                catch { fechar(); continue; } // 3 s sem voz: solta o aparelho de som
                // pedido de teste de rede do PC da TV: responde com uma rajada medida (TesteRede)
                if (d.Length >= 8 && d[0] == 'T' && d[1] == 'Q' && Util.Confiavel(de.Address.ToString())) { TesteRede.Responder(d, de, udp); continue; }
                if (d.Length < 6 || d[0] != 'T' || d[1] != 'M' || !Util.RedeDeCasa(de.Address.ToString())) continue;
                // v31: voz só entra no microfone virtual com uma transmissão aberta (o microfone é só da TV de casa):
                // antes qualquer aparelho da rede podia falar no seu Discord pelo "Steam Streaming Microphone"
                if ((DateTime.Now - conferiuTransmissao).TotalSeconds > (transmitindo ? 15 : 3)) { transmitindo = Motor.AlguemConectadoAgora(); conferiuTransmissao = DateTime.Now; }
                if (!transmitindo) continue;
                try
                {
                    if (h == IntPtr.Zero)
                    {
                        int dev = SaidaDoMicrofoneVirtual();
                        if (dev < 0) { App.Anotar("microfone: não achei o Steam Streaming Microphone"); Thread.Sleep(3000); continue; }
                        var f = Formato();
                        if (waveOutOpen(out h, (uint)dev, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) { h = IntPtr.Zero; continue; }
                    }
                    // devolve os blocos que já tocaram
                    for (int i = tocando.Count - 1; i >= 0; i--)
                        if ((Marshal.ReadInt32(tocando[i], OffFlags) & FEITO) != 0) { livres.Enqueue(tocando[i]); tocando.RemoveAt(i); }
                    // mais de 120 ms na fila: descarta para a voz não ficar atrasada
                    if (tocando.Count >= 6) continue;
                    IntPtr p = livres.Count > 0 ? livres.Dequeue() : NovoHdr();
                    var hdr = (WaveHdr)Marshal.PtrToStructure(p, typeof(WaveHdr));
                    int n = Math.Min(Bloco, d.Length - 4);
                    Marshal.Copy(d, 4, hdr.dados, n);
                    waveOutUnprepareHeader(h, p, TamHdr);
                    hdr.tamanho = (uint)n; hdr.flags = 0;
                    Marshal.StructureToPtr(hdr, p, false);
                    waveOutPrepareHeader(h, p, TamHdr);
                    waveOutWrite(h, p, TamHdr);
                    tocando.Add(p);
                }
                catch (Exception e) { App.AnotarErro(e); fechar(); }
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "TELAR microfone recebe" };
        t.Start();
    }

    // regra do firewall do PC Forte (só rede de casa e Tailscale); precisa de administrador
    public static void LiberarFirewall()
    {
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall delete rule name=\"TELAR Microfone\"", 20000);
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall add rule name=\"TELAR Microfone\" dir=in action=allow protocol=udp localport=" + Porta + " remoteip=" + Motor.Origens + " enable=yes", 20000);
    }
}

// teste real de rede antes de jogar no Wi-Fi: o PC da TV pede, o PC Forte manda uma rajada de pacotes do tamanho dos
// de vídeo no ritmo pedido (pela mesma porta do microfone, já liberada no firewall), e o PC da TV mede o que chegou:
// Mbps entregues, perda e jitter. A taxa do jogo sai dessa medição, não de um número fixo.
static class TesteRede
{
    const int Tam = 1200;
    public class Resultado { public double Mbps, Perda, JitterMs; public int Pedido; public DateTime Quando; public string Ip; public override string ToString() { return Mbps.ToString("0") + " Mbps entregues, perda " + Perda.ToString("0.0") + "%, jitter " + JitterMs.ToString("0.0") + " ms"; } }
    static DateTime ultimo = DateTime.MinValue;
    // v25: o PC da TV mede o Wi-Fi logo antes de abrir o jogo: serve de aviso de que alguém vai usar o PC Forte
    public static DateTime UltimoPedido = DateTime.MinValue;

    // PC Forte: TQ + id(2) + Mbps(2) + ms(2)
    // responde pelo mesmo socket da porta 47700: o firewall do PC da TV só deixa entrar a resposta vinda da porta que ele chamou
    // v31: limite por endereço de quem pede. Um pedido de 8 bytes devolve até dezenas de megabytes: com o endereço de origem
    // falsificado, um aparelho qualquer da rede usava o PC Forte para inundar outro (a TV, o roteador) sem parar.
    // Agora: no máximo 4 rajadas por minuto para o mesmo endereço e 8 por minuto no total, uma de cada vez (2 s entre elas).
    // O uso normal é 1 rajada por conexão (mais as reconexões e o botão "Medir" das Configurações)
    static readonly Dictionary<string, List<DateTime>> porEndereco = new Dictionary<string, List<DateTime>>();
    static readonly List<DateTime> todos = new List<DateTime>();
    static bool Liberado(string ip)
    {
        lock (todos)
        {
            var agora = DateTime.UtcNow;
            if ((agora - ultimo).TotalSeconds < 2) return false;
            todos.RemoveAll(t => (agora - t).TotalSeconds > 60);
            if (todos.Count >= 8) return false;
            List<DateTime> meus;
            if (!porEndereco.TryGetValue(ip, out meus)) porEndereco[ip] = meus = new List<DateTime>();
            meus.RemoveAll(t => (agora - t).TotalSeconds > 60);
            if (meus.Count >= 4) return false;
            meus.Add(agora); todos.Add(agora); ultimo = agora;
            // não deixa a lista de endereços crescer para sempre
            if (porEndereco.Count > 64) foreach (var k in porEndereco.Where(p => p.Value.Count == 0 || (agora - p.Value[p.Value.Count - 1]).TotalSeconds > 60).Select(p => p.Key).ToList()) porEndereco.Remove(k);
            return true;
        }
    }

    public static void Responder(byte[] d, IPEndPoint para, UdpClient u)
    {
        if (!Liberado(para.Address.ToString())) return;
        UltimoPedido = DateTime.Now;
        // v31: teto de 200 Mbps por 1,5 s (era 300 por 2 s); o TELAR nunca pede mais que 160 Mbps por 1,5 s
        int mbps = Math.Min(200, (d[4] << 8) | d[5]), ms = Math.Min(1500, (d[6] << 8) | d[7]);
        if (mbps <= 0 || ms <= 0) return;
        byte id0 = d[2], id1 = d[3];
        new Thread(() =>
        {
            try
            {
                {
                    var pk = new byte[Tam]; pk[0] = (byte)'T'; pk[1] = (byte)'R'; pk[2] = id0; pk[3] = id1;
                    long total = (long)mbps * 1000000 / 8 / Tam * ms / 1000;
                    var sw = Stopwatch.StartNew();
                    for (long i = 0; i < total; i++)
                    {
                        // ritmo certinho: o pacote i sai no instante i × duração / total
                        while (sw.Elapsed.TotalMilliseconds < i * (double)ms / total) Thread.SpinWait(20);
                        BitConverter.GetBytes((int)i).CopyTo(pk, 4);
                        BitConverter.GetBytes((int)total).CopyTo(pk, 8);
                        BitConverter.GetBytes(sw.Elapsed.Ticks).CopyTo(pk, 12);
                        try { u.Send(pk, Tam, para); } catch { }
                    }
                }
            }
            catch (Exception e) { App.AnotarErro(e); }
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "TELAR teste de rede" }.Start();
    }

    // PC da TV: pede 'mbps' por 'ms' e mede. null se o PC Forte não respondeu (versão antiga ou firewall)
    public static Resultado Medir(string ip, int mbps, int ms)
    {
        try
        {
            using (var u = new UdpClient(0))
            {
                u.Client.ReceiveBufferSize = 16 * 1024 * 1024;
                u.Client.ReceiveTimeout = 1500;
                var id = new byte[2]; new Random().NextBytes(id);
                var q = new byte[] { (byte)'T', (byte)'Q', id[0], id[1], (byte)(mbps >> 8), (byte)mbps, (byte)(ms >> 8), (byte)ms };
                u.Send(q, q.Length, ip, Microfone.Porta);
                var sw = Stopwatch.StartNew();
                int recebidos = 0, total = 0; long bytes = 0; double primeiro = -1, ultimoT = 0;
                double atrasoAnt = double.NaN, somaJitter = 0; int nJitter = 0;
                IPEndPoint de = null;
                while (sw.ElapsedMilliseconds < ms + 3000)
                {
                    byte[] d;
                    try { d = u.Receive(ref de); } catch { if (recebidos > 0) break; else continue; }
                    if (d.Length < 20 || d[0] != 'T' || d[1] != 'R' || d[2] != id[0] || d[3] != id[1]) continue;
                    double agora = sw.Elapsed.TotalMilliseconds;
                    if (primeiro < 0) primeiro = agora;
                    ultimoT = agora; recebidos++; bytes += d.Length;
                    total = BitConverter.ToInt32(d, 8);
                    double enviado = BitConverter.ToInt64(d, 12) / 10000.0;
                    double atraso = agora - enviado; // relógios diferentes: só a variação importa
                    if (!double.IsNaN(atrasoAnt)) { somaJitter += Math.Abs(atraso - atrasoAnt); nJitter++; }
                    atrasoAnt = atraso;
                }
                if (recebidos < 10 || total <= 0) return null;
                double dur = Math.Max(ms * 0.5, ultimoT - primeiro);
                return new Resultado
                {
                    Ip = ip, Quando = DateTime.Now, Pedido = mbps,
                    Mbps = bytes * 8.0 / (dur / 1000.0) / 1e6, // bits por segundo do primeiro ao último pacote
                    Perda = Math.Max(0, 100.0 * (total - recebidos) / total),
                    JitterMs = nJitter > 0 ? somaJitter / nJitter : 0
                };
            }
        }
        catch (Exception e) { App.AnotarErro(e); return null; }
    }
}

static class Receptor
{
    static ProcessStartInfo Info(string args, bool oculto)
    {
        // sem console sempre: assim o receptor grava o registro dele num arquivo da pasta (é dali que o TELAR
        // lê a resolução e os FPS que chegaram); a janela da transmissão aparece normal
        return new ProcessStartInfo(App.ClienteExe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = oculto ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
            WorkingDirectory = Path.GetDirectoryName(App.ClienteExe)
        };
    }
    public static Process Abrir(string args, bool oculto) { return Process.Start(Info(args, oculto)); }
    public static int Rodar(string args, int timeoutMs)
    {
        try
        {
            using (var p = Process.Start(Info(args, true)))
            {
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -999; }
                return p.ExitCode;
            }
        }
        catch { return -998; }
    }
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct DEVMODE
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
    public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
    public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
    public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
    public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
        dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
}

static class Tela
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
    // largura, altura e Hz da tela principal (a TV, no PC da TV)
    public static int[] Atual()
    {
        var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        EnumDisplaySettings(null, -1, ref dm);
        return new[] { dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency };
    }
    // a maior taxa de atualização que a tela aceita na resolução atual (o receptor em tela cheia muda para ela)
    public static int MaxHz()
    {
        var atual = Atual();
        int max = atual[2];
        var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        for (int i = 0; i < 2000 && EnumDisplaySettings(null, i, ref dm); i++)
            if (dm.dmPelsWidth == atual[0] && dm.dmPelsHeight == atual[1] && dm.dmDisplayFrequency > max && dm.dmDisplayFrequency <= 240) max = dm.dmDisplayFrequency;
        return max;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE { public int cb; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString; public int StateFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID, DeviceKey; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string dev, int i, ref DISPLAY_DEVICE dd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string dev, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr lParam);

    // monitor virtual ligado abaixo da maior taxa que oferece na resolução atual? sobe (ex.: 60 -> 120 Hz). Devolve o Hz final, ou 0
    public static int MaiorHzNoMonitorVirtual()
    {
        try
        {
            var dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            for (int i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)))
            {
                if ((dd.StateFlags & 1) == 0 || dd.DeviceString == null || !dd.DeviceString.Contains("Virtual Display")) continue;
                var atual = new DEVMODE(); atual.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (!EnumDisplaySettings(dd.DeviceName, -1, ref atual)) return 0;
                int melhor = atual.dmDisplayFrequency; var alvo = atual;
                var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                for (int m = 0; m < 2000 && EnumDisplaySettings(dd.DeviceName, m, ref dm); m++)
                    if (dm.dmPelsWidth == atual.dmPelsWidth && dm.dmPelsHeight == atual.dmPelsHeight && dm.dmDisplayFrequency > melhor && dm.dmDisplayFrequency <= 144)
                    { melhor = dm.dmDisplayFrequency; alvo = dm; }
                if (melhor == atual.dmDisplayFrequency) return melhor;
                alvo.dmFields = 0x80000 | 0x400000 | 0x100000; // largura, altura, frequência
                alvo.dmFields |= 0x40000;
                int r = ChangeDisplaySettingsEx(dd.DeviceName, ref alvo, IntPtr.Zero, 0x1 /* CDS_UPDATEREGISTRY */, IntPtr.Zero);
                App.Anotar("monitor virtual: " + atual.dmDisplayFrequency + " Hz -> " + melhor + " Hz" + (r == 0 ? "" : " (falhou: " + r + ")"));
                return r == 0 ? melhor : atual.dmDisplayFrequency;
            }
        }
        catch (Exception e) { App.AnotarErro(e); }
        return 0;
    }
}

// ---------------- motor (Sunshine no PC Forte) ----------------
static class Motor
{
    public const string Usuario = "telar";
    // senha interna do motor: fica junto do motor (gravada só como administrador).
    // v31: lida só pelas contas do Windows que usam o TELAR neste PC (ver ProtegerSegredos), não mais por qualquer usuário
    static string ArqSenha { get { return Path.Combine(App.MotorDir, "config", "telar.key"); } }
    // v31: resumo da instalação do motor, para a janela mostrar. Fica numa pasta onde só administrador grava; antes o lado
    // administrador gravava na pasta temporária do usuário (%TEMP%), onde outro programa podia pôr um atalho no lugar do
    // arquivo e fazer o lado administrador escrever por cima de um arquivo do sistema
    public static string ArqResumo { get { return Path.Combine(App.ProgramFiles, "TELAR", "instalacao.txt"); } }
    // a conta do Windows que está usando o TELAR, para o lado administrador liberar a senha interna só para ela
    public static string ArgConta()
    {
        try { return " --sid " + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; } catch { return ""; }
    }
    static string ContaDoPedido()
    {
        var a = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(a, "--sid");
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : "";
    }
    // PC que só recebe acesso remoto (instalado pelo TELAR-Acesso-Remoto.exe, sem PC da TV em casa).
    // Instalações antigas não têm a marca "forte.remoto": lá vale a chave que o instalador remoto sempre deixou no config.ini
    public static bool SoAcessoRemoto(Config cfg)
    {
        string r = cfg.Get("forte.remoto");
        return r == "1" || (r == "" && cfg.Tem("forte.ligarTailscale"));
    }

    public static bool Instalado { get { return File.Exists(App.MotorExe); } }
    public static bool Configurado { get { return File.Exists(ArqSenha) || File.Exists(Path.Combine(App.Pasta, "motor.dat")); } }
    public static bool Ligado
    {
        get
        {
            try { using (var s = new ServiceController(App.Servico)) return s.Status == ServiceControllerStatus.Running; }
            catch { return false; }
        }
    }
    public static string Senha()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(ArqSenha), null, DataProtectionScope.LocalMachine)); }
        catch { }
        // instalações até a v4 guardavam a senha na pasta do usuário
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(App.Pasta, "motor.dat")), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    // botão "Reparar motor": refaz a configuração como administrador
    public static bool Reparar(Action<string> log)
    {
        if (!Instalado) { log("O motor não está instalado. Rode o TELAR-Setup.exe de novo."); return false; }
        log("Ajustando o motor (o Windows vai pedir permissão de administrador)...");
        var comecou = DateTime.UtcNow;
        try
        {
            var psi = new ProcessStartInfo(Application.ExecutablePath, "--instalar-forte" + ArgConta()) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using (var p = Process.Start(psi))
            {
                while (!p.HasExited) { Application.DoEvents(); Thread.Sleep(100); }
                if (p.ExitCode != 0) log("  falhou (código " + p.ExitCode + ")");
            }
        }
        catch { log("  Permissão negada. Clique de novo e aceite o pedido do Windows."); return false; }
        // só mostra o resumo desta vez (um resumo antigo ficaria na tela se a instalação nem chegou a rodar)
        try { if (File.Exists(ArqResumo) && File.GetLastWriteTimeUtc(ArqResumo) >= comecou.AddSeconds(-2)) foreach (var l in File.ReadAllLines(ArqResumo)) log("  " + l); } catch { }
        return Ligado;
    }

    // roda como administrador (pelo instalador ou pelo botão Reparar):
    // ajusta o motor para a placa, cria a senha interna, o serviço, o firewall e o driver de controle
    public static int InstalarForte()
    {
        // duas execuções ao mesmo tempo (ex.: clique duplo em Reparar) gravariam senhas diferentes; uma espera a outra
        using (var mx = new Mutex(false, @"Global\TELAR-Motor-Instalar"))
        {
            try { mx.WaitOne(TimeSpan.FromMinutes(10)); } catch (AbandonedMutexException) { }
            try { return InstalarForteUmaVez(); }
            finally { try { mx.ReleaseMutex(); } catch { } }
        }
    }

    static int InstalarForteUmaVez()
    {
        var resumo = new List<string>();
        try
        {
            var bytes = new byte[18]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(bytes);
            string senha = Convert.ToBase64String(bytes).Replace('+', 'x').Replace('/', 'y').Replace("=", "");

            string gpus = Placas();
            var ajustes = AjustesDesejados(gpus);
            // v31: sobra de instalações antigas, que gravavam o resumo na pasta temporária do usuário
            try { File.Delete(Path.Combine(Path.GetTempPath(), "telar-motor.txt")); } catch { }
            resumo.Add(gpus.Contains("NVIDIA") ? "Placa: NVIDIA (NVENC, latência mínima)" : gpus.Contains("Radeon") || gpus.Contains("AMD") ? "Placa: AMD (AMF, ultra baixa latência)" : "Placa: Intel (QuickSync)");

            // o motor precisa estar parado de vez: se ainda estiver fechando, ele regrava o estado com a senha antiga
            PararMotor();

            Directory.CreateDirectory(Path.GetDirectoryName(App.MotorConf));
            var linhas = File.Exists(App.MotorConf) ? File.ReadAllLines(App.MotorConf).ToList() : new List<string>();
            var chaves = new HashSet<string>(ajustes.Select(p => p.Key));
            linhas = linhas.Where(l => { int i = l.IndexOf('='); return i < 0 || !chaves.Contains(l.Substring(0, i).Trim()); }).ToList();
            // valor null = o ajuste não deve existir (fica o padrão do motor)
            linhas.AddRange(ajustes.Where(p => p.Value != null).Select(p => p.Key + " = " + p.Value));
            File.WriteAllLines(App.MotorConf, linhas.ToArray(), new UTF8Encoding(false));

            GravarSenha(senha);
            ProtegerSegredos();

            RegrasFirewall();
            try { File.WriteAllText(MarcaSeguranca, DateTime.Now.ToString("s")); } catch { }
            resumo.Add("Firewall liberado para o motor e o microfone (só rede de casa e Tailscale)");

            // driver de controle virtual (Xbox/PS) para os controles ligados no PC da TV
            string driver = Path.Combine(Path.GetDirectoryName(App.MotorDir), "drivers", "ViGEmBus.exe");
            bool temDriver = Util.Rodar(Sis.Sc, "query ViGEmBus", 10000).Contains("ViGEmBus");
            if (!temDriver && File.Exists(driver))
            {
                int c = Util.RodarCodigo(driver, "/exenoui /qn /norestart", 5 * 60 * 1000);
                resumo.Add(c == 0 || c == 3010 ? "Driver de controle instalado" : "Driver de controle não instalou (código " + c + ")");
            }
            else if (temDriver) resumo.Add("Driver de controle já instalado");

            // monitor virtual: com o monitor desligado no botão a TV continua recebendo imagem
            resumo.Add(MonitorVirtual.InstalarAdmin());

            Util.RodarCodigo(Sis.Powercfg, "/change standby-timeout-ac 0", 10000);
            // a rede de casa vira Privada; a do Tailscale NÃO (senão compartilhamento de arquivos e outros serviços do Windows
            // ficariam abertos para os PCs dos amigos que entraram no seu Tailscale)
            Util.RodarCodigo(Sis.PowerShell, "-NoProfile -NonInteractive -Command \"Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -ne 'DomainAuthenticated' -and $_.InterfaceAlias -notlike '*Tailscale*' } | Set-NetConnectionProfile -NetworkCategory Private\"", 30000);
            resumo.Add("PC Forte não entra mais em suspensão na tomada");
            resumo.Add("Rede marcada como Privada");

            // serviço que liga o motor junto com o Windows
            string svc = "\"" + Path.Combine(App.MotorDir, "tools", "sunshinesvc.exe") + "\"";
            bool existe = Util.Rodar(Sis.Sc, "query " + App.Servico, 10000).Contains(App.Servico);
            Util.RodarCodigo(Sis.Sc, (existe ? "config " : "create ") + App.Servico + " binPath= \"" + svc.Replace("\"", "\\\"") + "\" start= auto DisplayName= \"TELAR Motor\"", 20000);
            Util.RodarCodigo(Sis.Sc, "description " + App.Servico + " \"Transmite a tela, o áudio e recebe os controles do TELAR.\"", 10000);
            LigarMotor();
            // confere se a senha interna funciona; se o motor recusar, grava de novo com ele parado
            if (ConferirSenha() == HttpStatusCode.Unauthorized)
            {
                PararMotor(); GravarSenha(senha); LigarMotor();
                resumo.Add(ConferirSenha() == HttpStatusCode.OK ? "Senha interna regravada" : "Senha interna ainda recusada");
            }
            resumo.Add("Motor ligado");
            // a chave particular do motor nasce na primeira vez que ele liga: fecha de novo agora que ela existe
            ProtegerSegredos();
            File.WriteAllLines(ArqResumo, resumo.ToArray());
            return 0;
        }
        catch (Exception e)
        {
            resumo.Add("Erro: " + e.Message);
            try { File.WriteAllLines(ArqResumo, resumo.ToArray()); } catch { }
            return 1;
        }
    }

    static string Placas()
    {
        string gpus = "";
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                foreach (ManagementObject o in q.Get()) gpus += o["Name"] + "; ";
        }
        catch { }
        return gpus;
    }

    // ajustes do motor que o TELAR quer (os mesmos na instalação e na atualização automática).
    // Valor null = o ajuste não deve existir no arquivo do motor (fica o padrão dele)
    static List<KeyValuePair<string, string>> AjustesDesejados(string gpus)
    {
        var cfg = Config.Carregar();
        return AjustesDesejados(gpus, SoAcessoRemoto(cfg), cfg.Get("forte.quadroMaior") == "1");
    }
    static List<KeyValuePair<string, string>> AjustesDesejados(string gpus, bool soRemoto, bool quadroMaior)
    {
        var a = new List<KeyValuePair<string, string>>();
        Action<string, string> A = (k, v) => a.Add(new KeyValuePair<string, string>(k, v));
        // v31 (revisão dos ajustes de imagem, conferidos no código do motor desta versão):
        //  - NVIDIA: nvenc_preset 2 com twopass quarter_res é o ponto de menor atraso que ainda acerta o tamanho dos quadros;
        //    presets mais altos gastam tempo de placa que em 1440p a 120 FPS vira quadro atrasado. Fica como está.
        //  - AMD: CBR + "lowlatency_high_quality" + "quality" + VBAQ: medido neste PC (RX 6900 XT) em 1440p120: 5,1 ms de
        //    codificação em média, com folga dentro dos 8,3 ms de cada quadro. Fica como está.
        //  - Intel: veryfast mantém 120 FPS nas placas integradas; mais qualidade ali custa quadros. Fica como está.
        //  - O motor limita CADA quadro a (taxa ÷ FPS pedido). Jogo a 65 FPS numa transmissão de 120 usa só ~65/120 da taxa
        //    (é a conta dos 24,5 de 55 Mbps medidos na TV), e os quadros repetidos do minimum_fps_target não mudam esse teto.
        //    "forte.quadroMaior=1" no config.ini do PC Forte é um TESTE, desligado de fábrica, que deixa o quadro passar do teto
        //    (AMD: sem HRD, com limite de 1 Mbit por quadro; NVIDIA: teto dobrado). Pode dar mais perda no Wi-Fi: por isso
        //    não vem ligado. Sem a chave o motor fica exatamente como na v30.
        if (gpus.Contains("NVIDIA"))
        {
            A("encoder", "nvenc"); A("nvenc_preset", "2"); A("nvenc_twopass", "quarter_res");
            A("nvenc_vbv_increase", quadroMaior ? "100" : null);
        }
        else if (gpus.Contains("Radeon") || gpus.Contains("AMD"))
        {
            A("encoder", "amdvce"); A("amd_usage", "lowlatency_high_quality"); A("amd_rc", "cbr"); A("amd_quality", "quality"); A("amd_vbaq", "enabled");
            // segura o tamanho de cada quadro: troca brusca de cena não vira um quadro gigante sem proteção contra perda (engasgo no Wi-Fi)
            A("amd_enforce_hrd", quadroMaior ? "disabled" : "enabled");
            A("amd_max_au_size", quadroMaior ? "1000000" : null);
        }
        else { A("encoder", "quicksync"); A("qsv_preset", "veryfast"); }
        // durante a transmissão a tela do PC Forte acompanha o FPS da TV (ex.: 144 Hz vira 120 Hz): os quadros saem
        // em ritmo certinho, sem tremidas; quando a TV desconecta a tela volta ao normal
        // v28: volta ao padrão de 20%. Com 30% o motor tirava mais taxa da imagem (55 Mbps pedidos -> 37,5 para o vídeo, medido 05/12)
        // e as perdas continuaram virando quadro-chave (93 IDR para 91 perdas): as perdas vêm em rajada, maiores que a correção
        A("fec_percentage", "20");
        // v30: jogo abaixo de 120 (ex.: Forza a 60-70) deixava a imagem borrada a 120 FPS pedidos: o codificador reparte a taxa por
        // 120 quadros e, com só ~65 chegando, saía metade (medido na TV: 24,5 de 55 Mbps). O motor só repete quadros abaixo da
        // metade do FPS pedido (padrão 0 = 60). Com 120 ele completa os 120 com quadros repetidos, que quase não gastam taxa,
        // e a taxa que sobra vai para os quadros de verdade
        // v31: num PC que só recebe acesso remoto (a 60 FPS, pela internet) o 120 fazia o motor mandar ~60 quadros repetidos
        // por segundo além dos 60 de verdade. Cada repetido sai como 3 pacotes cheios (1 de dados + 2 de correção de erro):
        // ~2 Mbps com imagem em movimento e ~3,5 Mbps com a tela parada, tirados de uma internet que já é curta.
        // Lá fica o padrão do motor (0 = metade do FPS pedido). No PC Forte de casa continua 120.
        A("minimum_fps_target", soRemoto ? "0" : "120");
        A("dd_configuration_option", "verify_only"); A("dd_refresh_rate_option", "auto"); A("dd_config_revert_on_disconnect", "enabled");
        A("sunshine_name", "TELAR " + Environment.MachineName);
        A("system_tray", "disabled");
        A("origin_web_ui_allowed", "pc");
        // v31: vídeo e áudio criptografados também na rede de casa (o padrão do motor manda aberto na rede local: qualquer
        // aparelho no mesmo Wi-Fi podia gravar a tela, com processos e documentos do escritório). Custo quase zero:
        // AES por hardware, menos de 1 ms por quadro
        A("lan_encryption_mode", "1");
        A("wan_encryption_mode", "1");
        // o motor nunca abre porta no roteador sozinho: de fora, só pelo Tailscale
        A("upnp", "disabled");
        return a;
    }

    // atualiza os ajustes do motor sem pedir administrador, pela interface do próprio motor (que roda como serviço).
    // Só reinicia o motor se ninguém conectou desde que ele ligou, para nunca derrubar uma transmissão.
    // Devolve null quando não precisou mudar nada.
    public static string AtualizarAjustes()
    {
        var js = new System.Web.Script.Serialization.JavaScriptSerializer();
        var atual = js.Deserialize<Dictionary<string, object>>(Api("GET", null, "/api/config"));
        foreach (var k in new[] { "status", "platform", "version" }) atual.Remove(k);
        var falta = AjustesDesejados(Placas()).Where(p => p.Value == null ? atual.ContainsKey(p.Key)
            : !atual.ContainsKey(p.Key) || Convert.ToString(atual[p.Key], CultureInfo.InvariantCulture) != p.Value).ToList();
        // v28: aplica assim que ninguém estiver transmitindo (antes esperava o PC reiniciar, e o ajuste da v26 ficou horas sem valer)
        if (falta.Count == 0 || AlguemConectadoAgora()) return null;
        foreach (var p in falta) { if (p.Value == null) atual.Remove(p.Key); else atual[p.Key] = p.Value; }
        if (!Api("POST", js.Serialize(atual), "/api/config").Replace(" ", "").Contains("\"status\":true")) return null;
        try { Api("POST", "{}", "/api/restart"); } catch { } // o motor fecha a conexão ao reiniciar
        for (int i = 0; i < 40; i++) { Thread.Sleep(1000); try { Api("GET", null, "/api/config"); return "Motor do TELAR otimizado: imagem mais estável e 120 Hz certinho."; } catch { } }
        return "Motor do TELAR otimizado. Ele está reiniciando.";
    }

    // alguém conectou desde que o motor ligou? (o registro do motor começa de novo a cada vez que ele liga)
    public static bool AlguemConectouDesdeQueLigou()
    {
        try
        {
            using (var fs = new FileStream(Path.Combine(App.MotorDir, "config", "sunshine.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs))
                return r.ReadToEnd().Contains("CLIENT CONNECTED");
        }
        catch { return true; } // na dúvida, não mexe
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint esFlags);
    // ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED enquanto alguém assiste; só ES_CONTINUOUS libera
    public static void ManterAcordado(bool sim) { SetThreadExecutionState(sim ? 0x80000003u : 0x80000000u); }

    // tem alguém transmitindo agora? (a última entrada/saída no registro do motor é uma entrada)
    public static bool AlguemConectadoAgora()
    {
        try
        {
            string txt;
            using (var fs = new FileStream(Path.Combine(App.MotorDir, "config", "sunshine.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) txt = r.ReadToEnd();
            return txt.LastIndexOf("CLIENT CONNECTED") > txt.LastIndexOf("CLIENT DISCONNECTED");
        }
        catch { return false; }
    }

    // encerra a transmissão que estiver rolando agora (o PC da TV continua conectado e pode jogar de novo depois)
    public static bool EncerrarTransmissao()
    {
        try { return Api("POST", "{}", "/api/apps/close").Replace(" ", "").Contains("\"status\":true"); }
        catch { return false; }
    }

    static void PararMotor()
    {
        try
        {
            using (var s = new ServiceController(App.Servico))
                if (s.Status != ServiceControllerStatus.Stopped) { s.Stop(); s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
        }
        catch { } // serviço ainda não existe
        for (int i = 0; i < 80 && Process.GetProcessesByName("sunshine").Length > 0; i++) Thread.Sleep(250);
        foreach (var p in Process.GetProcessesByName("sunshine")) try { p.Kill(); p.WaitForExit(5000); } catch { }
    }

    static void LigarMotor()
    {
        using (var s = new ServiceController(App.Servico))
        {
            if (s.Status != ServiceControllerStatus.Running) s.Start();
            s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
    }

    static void GravarSenha(string senha)
    {
        Util.RodarCodigo(App.MotorExe, "--creds " + Usuario + " " + senha, 30000);
        // v31: o arquivo nasce vazio e já fechado (ProtegerSegredos); só depois recebe a senha. Antes ele era liberado para
        // leitura de QUALQUER usuário e programa do PC, e quem tem essa senha manda no motor (que roda como sistema)
        if (!File.Exists(ArqSenha)) File.WriteAllBytes(ArqSenha, new byte[0]);
        ProtegerSegredos();
        File.WriteAllBytes(ArqSenha, ProtectedData.Protect(Encoding.UTF8.GetBytes(senha), null, DataProtectionScope.LocalMachine));
    }

    // v31: fecha os arquivos sensíveis da pasta do motor. Precisa de administrador.
    //  - telar.key (senha interna): só o sistema, os administradores e as contas do Windows que usam o TELAR neste PC
    //  - cakey.pem (chave particular do motor) e sunshine_state.json (senha do motor embaralhada e aparelhos pareados):
    //    só o sistema e os administradores; o TELAR não precisa ler nenhum dos dois
    // O registro (sunshine.log), a configuração e o certificado público continuam legíveis: o TELAR lê os três sem administrador
    static bool ContaValida(string sid) { return Regex.IsMatch(sid ?? "", @"^S-1-(5-21|12-1)(-\d{1,10}){4,7}$"); }
    public static void ProtegerSegredos()
    {
        try
        {
            string pasta = Path.Combine(App.MotorDir, "config");
            var contas = new List<string>();
            if (ContaValida(ContaDoPedido())) contas.Add(ContaDoPedido());
            try { string eu = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; if (ContaValida(eu)) contas.Add(eu); } catch { }
            // quem já tinha recebido leitura continua com ela (ex.: duas contas do Windows usando o TELAR no mesmo PC)
            try
            {
                if (File.Exists(ArqSenha))
                    foreach (System.Security.AccessControl.FileSystemAccessRule r in File.GetAccessControl(ArqSenha).GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)))
                        if (r.AccessControlType == System.Security.AccessControl.AccessControlType.Allow && ContaValida(r.IdentityReference.Value)) contas.Add(r.IdentityReference.Value);
            }
            catch { }
            Fechar(ArqSenha, contas.Distinct());
            Fechar(Path.Combine(pasta, "credentials", "cakey.pem"), new string[0]);
            Fechar(Path.Combine(pasta, "sunshine_state.json"), new string[0]);
        }
        catch (Exception e) { App.AnotarErro(e); }
    }
    // o arquivo deixa de herdar as permissões da pasta e passa a ter só estas
    static void Fechar(string arq, IEnumerable<string> leitores)
    {
        if (!File.Exists(arq)) return;
        var s = new System.Security.AccessControl.FileSecurity();
        s.SetAccessRuleProtection(true, false);
        foreach (var conta in new[] { System.Security.Principal.WellKnownSidType.LocalSystemSid, System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid })
            s.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(conta, null),
                System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        foreach (var l in leitores)
            s.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(l),
                System.Security.AccessControl.FileSystemRights.Read, System.Security.AccessControl.AccessControlType.Allow));
        File.SetAccessControl(arq, s);
    }

    // v31: o certificado apresentado em 127.0.0.1:47990 é o do motor deste PC? (o que está na pasta do motor, onde só
    // administrador grava). Sem o arquivo (motor nunca ligou) não há o que comparar e vale a regra antiga
    static byte[] certMotor; static DateTime certMotorDe; static readonly object certTrava = new object();
    public static bool CertificadoDoMotor(System.Security.Cryptography.X509Certificates.X509Certificate cert)
    {
        try
        {
            string arq = Path.Combine(App.MotorDir, "config", "credentials", "cacert.pem");
            if (!File.Exists(arq)) return true;
            if (cert == null) return false;
            byte[] esperado;
            lock (certTrava)
            {
                var de = File.GetLastWriteTimeUtc(arq);
                if (certMotor == null || de != certMotorDe)
                {
                    var m = Regex.Match(File.ReadAllText(arq), "-----BEGIN CERTIFICATE-----([A-Za-z0-9+/=\\s]+)-----END CERTIFICATE-----");
                    if (!m.Success) return false;
                    certMotor = Convert.FromBase64String(Regex.Replace(m.Groups[1].Value, "\\s+", ""));
                    certMotorDe = de;
                }
                esperado = certMotor;
            }
            return esperado.SequenceEqual(cert.GetRawCertData());
        }
        catch { return false; }
    }

    // gravado (só administrador escreve na pasta do motor) quando o firewall restrito da v31 foi aplicado
    public static string MarcaSeguranca { get { return Path.Combine(App.MotorDir, "config", "seg-v31.ok"); } }
    // rede de casa (qualquer faixa privada, para casas com dois roteadores) e Tailscale (IPv4 e IPv6); nunca a internet aberta
    public const string Origens = "localsubnet,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,100.64.0.0/10,fd7a:115c:a1e0::/48";
    // v31: o motor só aceita conexão da rede de casa e do Tailscale. Antes a regra liberava o sunshine.exe para qualquer
    // endereço: com o roteador abrindo porta sozinho (UPnP) ou um IPv6 público, o motor ficava exposto na internet.
    // Precisa de administrador.
    public static void RegrasFirewall()
    {
        string fw = "\"" + App.MotorExe + "\"";
        const string origem = "remoteip=" + Origens;
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall delete rule name=\"TELAR Motor\"", 20000);
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall add rule name=\"TELAR Motor\" dir=in action=allow protocol=tcp program=" + fw + " " + origem + " enable=yes", 20000);
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall add rule name=\"TELAR Motor\" dir=in action=allow protocol=udp program=" + fw + " " + origem + " enable=yes", 20000);
        // as regras que o Sunshine cria sozinho na instalação dele (nome "Sunshine") liberam para qualquer endereço: fora
        Util.RodarCodigo(Sis.Netsh, "advfirewall firewall delete rule name=\"Sunshine\"", 20000);
        Microfone.LiberarFirewall();
    }

    // --seguranca (como administrador, uma vez depois de atualizar para a v31): firewall restrito, senha e chave do motor
    // fechadas, e rede do Tailscale de volta para Pública (as versões antigas marcavam todas as redes como Privadas).
    // Atenção: o próprio Tailscale marca a rede dele como Particular de novo quando reconecta (está no código dele,
    // setPrivateNetwork). Quem segura de verdade o que os amigos alcançam é a regra do firewall acima e a regra de acesso
    // do Tailscale (fonte\tailscale-acl-telar.json, etiqueta tag:telar-amigo)
    public static int AplicarSegurancaAdmin()
    {
        try
        {
            if (Instalado) RegrasFirewall(); else Microfone.LiberarFirewall();
            // a senha interna e a chave particular do motor deixam de ser legíveis por qualquer usuário do PC
            if (Instalado) ProtegerSegredos();
            try { File.WriteAllText(MarcaSeguranca, DateTime.Now.ToString("s")); } catch { }
            Util.RodarCodigo(Sis.PowerShell, "-NoProfile -NonInteractive -Command \"Get-NetConnectionProfile | Where-Object { $_.InterfaceAlias -like '*Tailscale*' } | Set-NetConnectionProfile -NetworkCategory Public\"", 30000);
            return 0;
        }
        catch (Exception e) { App.AnotarErro(e); return 1; }
    }

    // espera o motor responder e diz se aceitou a senha (OK) ou recusou (Unauthorized)
    static HttpStatusCode ConferirSenha()
    {
        for (int i = 0; i < 20; i++)
        {
            try { Api("GET", null); return HttpStatusCode.OK; }
            catch (WebException e)
            {
                var hr = e.Response as HttpWebResponse;
                if (hr != null) return hr.StatusCode;
            }
            Thread.Sleep(1000);
        }
        return HttpStatusCode.ServiceUnavailable;
    }

    // libera um PC da TV que está mostrando o PIN
    static string Api(string metodo, string corpoJson) { return Api(metodo, corpoJson, "/api/pin"); }

    // aparelhos (PCs da TV) que já conectaram: pares nome|uuid
    public static List<string[]> ListarAparelhos()
    {
        var r = new List<string[]>();
        try
        {
            string json = Api("GET", null, "/api/clients/list");
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(json, "\\{[^{}]*\\}"))
            {
                var n = System.Text.RegularExpressions.Regex.Match(m.Value, "\"name\"\\s*:\\s*\"([^\"]*)\"");
                var u = System.Text.RegularExpressions.Regex.Match(m.Value, "\"uuid\"\\s*:\\s*\"([^\"]*)\"");
                if (u.Success) r.Add(new[] { n.Success && n.Groups[1].Value != "" ? n.Groups[1].Value : "PC da TV", u.Groups[1].Value });
            }
        }
        catch { }
        return r;
    }

    public static bool Desconectar(string uuid)
    {
        try { return Api("POST", "{\"uuid\":" + Json(uuid) + "}", "/api/clients/unpair").Replace(" ", "").Contains("\"status\":true"); }
        catch { return false; }
    }

    // v31: texto dentro de um pedido ao motor, com aspas, barras e caracteres de controle escapados do jeito certo
    // (antes só as aspas eram tiradas: um nome terminado em "\" quebrava o pedido)
    static string Json(string texto) { return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(texto ?? ""); }

    static string Api(string metodo, string corpoJson, string caminho)
    {
        var req = (HttpWebRequest)WebRequest.Create("https://127.0.0.1:47990" + caminho);
        req.Method = metodo; req.Timeout = 5000; req.ReadWriteTimeout = 10000;
        // v31: direto para este PC, sem passar por nenhum proxy configurado no Windows (o pedido leva a senha interna)
        req.Proxy = null; req.AllowAutoRedirect = false;
        req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Usuario + ":" + Senha()));
        // o motor bloqueia pedidos sem origem conhecida (proteção CSRF)
        req.Headers["Origin"] = "https://localhost:47990"; req.Referer = "https://localhost:47990/pin";
        if (corpoJson != null)
        {
            req.ContentType = "application/json";
            var corpo = Encoding.UTF8.GetBytes(corpoJson);
            using (var s = req.GetRequestStream()) s.Write(corpo, 0, corpo.Length);
        }
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var r = new StreamReader(resp.GetResponseStream())) return r.ReadToEnd();
    }

    // o "código" que os dois lados calculam sozinhos a partir da identidade do motor (ninguém digita nada)
    static string codigoRede = "";
    static string CodigoDaRedeDaqui()
    {
        if (codigoRede != "") return codigoRede;
        var info = Util.InfoMotor("127.0.0.1", 3000);
        if (info != null && info[1] != "") codigoRede = Util.CodigoDaRede(info[1]);
        return codigoRede;
    }

    // confirma sozinho, sem código, os PCs da TV que pediram para conectar da rede de casa ou do seu Tailscale.
    // Pedidos vindos da internet aberta são ignorados. null = nenhum pedido; "" = conectou um; outro texto = aviso
    static readonly HashSet<string> recusados = new HashSet<string>();
    static readonly HashSet<string> tentados = new HashSet<string>();

    // pedidos de outra cidade (Tailscale): na primeira vez a pessoa daqui escolhe Aceitar ou Recusar;
    // aceitou uma vez, aquele PC entra sempre sem perguntar de novo (igual ao PC da TV de casa)
    public static string ConfirmarPedidos() { return ConfirmarPedidos(null); }
    public static string ConfirmarPedidos(Func<string, string, bool> perguntar)
    {
        try
        {
            // {"pairings":[{"address":"192.168.3.20","id":"...","name":"..."}]}
            var pedidos = System.Text.RegularExpressions.Regex.Matches(Api("GET", null), "\\{[^{}]*\"id\"[^{}]*\\}");
            if (pedidos.Count == 0) return null;
            string pin = CodigoDaRedeDaqui();
            if (pin == "") return null;
            bool algum = false;
            // o mais novo primeiro, e cada pedido uma vez só: um pedido velho (de quem já desistiu) fica parado
            // no motor e a resposta a ele demora até estourar o tempo; sem isso ele travava os pedidos novos
            var vistos = new HashSet<string>();
            foreach (var m in pedidos.Cast<System.Text.RegularExpressions.Match>().Reverse())
            {
                var id = System.Text.RegularExpressions.Regex.Match(m.Value, "\"id\"\\s*:\\s*\"([^\"]+)\"");
                var end = System.Text.RegularExpressions.Regex.Match(m.Value, "\"address\"\\s*:\\s*\"([^\"]*)\"");
                if (!id.Success || !end.Success || !Util.Confiavel(end.Groups[1].Value)) continue;
                if (tentados.Contains(id.Groups[1].Value)) continue;
                // de cada aparelho só o pedido mais novo; os mais velhos ficam quietos (responder a eles trava o motor)
                if (!vistos.Add(end.Groups[1].Value)) { tentados.Add(id.Groups[1].Value); continue; }
                string ip = end.Groups[1].Value.Replace("::ffff:", "");
                string nome = "PC da TV (" + ip + ")";
                if (Util.Tailscale(ip))
                {
                    App.Anotar("pedido de fora " + ip + " id " + id.Groups[1].Value.Substring(0, 6));
                    if (recusados.Contains(id.Groups[1].Value)) continue;
                    var cfg = Config.Carregar();
                    string quem = Util.NomeTailscale(ip);
                    if (cfg.Get("aceito." + ip) != "1")
                    {
                        if (perguntar == null || !perguntar(ip, quem))
                        {
                            // recusou: não responde (o pedido morre sozinho do outro lado e não é perguntado de novo)
                            recusados.Add(id.Groups[1].Value); tentados.Add(id.Groups[1].Value);
                            continue;
                        }
                        cfg = Config.Carregar(); cfg.Set("aceito." + ip, "1"); cfg.Salvar();
                    }
                    nome = (quem != "" ? quem : "PC de fora") + " (" + ip + ")";
                }
                else
                {
                    // v31: na rede de casa o PRIMEIRO aparelho (o PC da TV) continua entrando sozinho, sem código.
                    // Um aparelho NOVO depois dele (visita no Wi-Fi, celular, notebook de outra pessoa) precisa de Aceitar
                    // aqui uma vez: antes qualquer um no Wi-Fi ganhava controle total deste PC sem ninguém saber.
                    // O aparelho aceito fica guardado pelo endereço E pela placa de rede (MAC): outro aparelho que pegue o
                    // endereço do PC da TV (ele desligado, ou o roteador deu o endereço para outro) não entra no lugar dele.
                    var cfg = Config.Carregar();
                    string mac = Util.Mac(ip), macAntes = cfg.Get("mac." + ip);
                    bool conhecido = cfg.Get("aceito." + ip) == "1" && (macAntes == "" || macAntes == mac);
                    if (!conhecido)
                    {
                        string quem = null;
                        // PC que só recebe acesso remoto (não tem PC da TV): ninguém da rede local entra sozinho, nem o primeiro
                        if (SoAcessoRemoto(cfg)) quem = "Um aparelho desta rede (" + ip + ")";
                        // rede marcada como Pública no Windows (hotel, café, faculdade), ou não deu para saber: sempre pergunta.
                        // O instalador e o botão "Reparar motor" marcam a rede em que o PC está como Particular (a de casa);
                        // rede em que o PC entrou depois disso o Windows deixa como Pública
                        else if (Util.RedePublica(ip) != false) quem = "Um aparelho desta rede (" + ip + ")";
                        else if (ListarAparelhos().Any(a => Util.RedeDeCasa(TelaForteIp(a[0])))) quem = "Um aparelho novo da rede de casa (" + ip + ")";
                        if (quem != null)
                        {
                            if (recusados.Contains(id.Groups[1].Value)) continue;
                            App.Anotar("pedido novo da rede local " + ip + (macAntes != "" && macAntes != mac ? " (a placa de rede mudou)" : ""));
                            if (perguntar == null || !perguntar(ip, quem))
                            {
                                recusados.Add(id.Groups[1].Value); tentados.Add(id.Groups[1].Value);
                                continue;
                            }
                        }
                    }
                    cfg = Config.Carregar(); cfg.Set("aceito." + ip, "1"); if (mac != "") cfg.Set("mac." + ip, mac); cfg.Salvar();
                }
                tentados.Add(id.Groups[1].Value);
                try
                {
                    string txt = Api("POST", "{\"pairing_id\":" + Json(id.Groups[1].Value) + ",\"pin\":" + Json(pin) + ",\"name\":" + Json(nome) + "}");
                    if (txt.Replace(" ", "").Contains("\"status\":true")) algum = true;
                    if (Util.Tailscale(ip)) App.Anotar("  confirmado " + nome + ": " + txt.Trim());
                }
                catch (WebException e)
                {
                    App.Anotar("  confirmar " + ip + " falhou: " + e.Message);
                    var hr = e.Response as HttpWebResponse;
                    if (hr != null && hr.StatusCode == HttpStatusCode.Unauthorized) throw;
                }
            }
            return algum ? "" : null;
        }
        catch (WebException e)
        {
            var hr = e.Response as HttpWebResponse;
            if (hr != null && hr.StatusCode == HttpStatusCode.Unauthorized) return "A senha interna do motor não bate. Clique em Reparar motor (lá embaixo).";
            return null;
        }
        catch { return null; }
    }

    // "PC da TV (192.168.3.20)" -> "192.168.3.20"
    static string TelaForteIp(string nome)
    {
        var m = System.Text.RegularExpressions.Regex.Match(nome ?? "", @"\((\d+\.\d+\.\d+\.\d+)\)");
        return m.Success ? m.Groups[1].Value : "";
    }

    public static string LiberarPin(string pin, string nome)
    {
        try
        {
            // pedidos de pareamento esperando: {"pairings":[{"address":..,"id":..,"name":..}]}
            var ids = System.Text.RegularExpressions.Regex.Matches(Api("GET", null), "\"id\"\\s*:\\s*\"([^\"]+)\"");
            if (ids.Count == 0) return "Nenhum PC da TV pediu pareamento. Clique em Parear no PC da TV primeiro.";
            // pode haver pedidos antigos esperando; tenta o PIN do mais novo para o mais velho
            for (int i = ids.Count - 1; i >= 0; i--)
            {
                string txt = Api("POST", "{\"pairing_id\":" + Json(ids[i].Groups[1].Value) + ",\"pin\":" + Json(pin) + ",\"name\":" + Json(nome) + "}");
                if (txt.Replace(" ", "").Contains("\"status\":true")) return "";
            }
            return "PIN errado. Confira o número que aparece na TV.";
        }
        catch (WebException e)
        {
            var hr = e.Response as HttpWebResponse;
            if (hr != null && hr.StatusCode == HttpStatusCode.Unauthorized) return "Senha interna do motor inválida. Clique em Reparar motor.";
            return "Não falou com o motor: " + e.Message;
        }
    }
}

// ---------------- qualidade ----------------
class Qualidade
{
    public string Chave, Nome;
    public Qualidade(string c, string n) { Chave = c; Nome = n; }
    public override string ToString() { return Nome; }

    public static readonly Qualidade[] Todas =
    {
        new Qualidade("auto", "✨ Automático (melhor possível)"),
        new Qualidade("2160x60", "4K 2160p 60fps"),
        new Qualidade("1440x120", "Quad HD 1440p 120fps"),
        new Qualidade("1440x60", "Quad HD 1440p 60fps"),
        new Qualidade("1080x120", "Full HD 1080p 120fps"),
        new Qualidade("1080x60", "Full HD 1080p 60fps"),
        new Qualidade("720x60", "720p 60fps (internet fraca)"),
    };

    public class Plano { public int Largura, Altura, Fps, Kbps; public string Aviso = ""; }

    public static Plano Resolver(string chave, bool fora, int hzTela)
    {
        var p = new Plano();
        bool aceita120 = hzTela >= 119;
        if (chave == "auto")
        {
            if (fora) chave = "1080x60";
            else if (aceita120) chave = "1440x120";
            else { chave = "1440x60"; p.Aviso = "A tela está em " + hzTela + " Hz, então o Automático usa 60 FPS."; }
        }
        p.Altura = int.Parse(chave.Split('x')[0]); p.Fps = int.Parse(chave.Split('x')[1]);
        p.Largura = p.Altura == 2160 ? 3840 : p.Altura == 1440 ? 2560 : p.Altura == 1080 ? 1920 : 1280;
        if (p.Fps == 120 && (fora || !aceita120))
        {
            p.Fps = 60;
            p.Aviso = fora ? "Fora de casa o TELAR trava em 60 FPS." : "A tela está em " + hzTela + " Hz. Usando 60 FPS. Coloque a TV em 120 Hz no Windows para liberar 120.";
        }
        if (fora) p.Kbps = p.Altura >= 2160 ? 20000 : p.Altura == 1440 ? 15000 : p.Altura == 1080 ? 12000 : 8000;
        else
        {
            var casa = new Dictionary<string, int> { { "2160x60", 80000 }, { "1440x120", 75000 }, { "1440x60", 45000 }, { "1080x120", 50000 }, { "1080x60", 30000 }, { "720x60", 15000 } };
            p.Kbps = casa[p.Altura + "x" + p.Fps];
        }
        return p;
    }
}

// ---------------- base visual ----------------
class Janela : Form
{
    protected readonly Font Normal = new Font("Segoe UI", 10f);
    public Janela(string titulo, int w, int h)
    {
        Text = titulo + "  ·  v" + App.Versao; BackColor = App.Fundo; ForeColor = App.Texto; Font = Normal;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(w, h);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
    }
    // deixa a janela maximizar: o conteúdo vai para um painel que fica centralizado
    protected void PermitirMaximizar()
    {
        var painel = new Panel { Size = ClientSize, BackColor = BackColor };
        foreach (var c in Controls.Cast<Control>().ToArray()) painel.Controls.Add(c);
        Controls.Add(painel);
        FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimumSize = Size;
        Resize += delegate { painel.Left = Math.Max(0, (ClientSize.Width - painel.Width) / 2); painel.Top = Math.Max(0, (ClientSize.Height - painel.Height) / 2); };
    }

    protected Label Rotulo(string t, int x, int y, int w, float tam, Color cor, bool negrito = false)
    {
        var l = new Label { Text = t, ForeColor = cor, AutoSize = false, Font = new Font(negrito ? "Segoe UI Semibold" : "Segoe UI", tam), Bounds = new Rectangle(x, y, w, (int)(tam * 2.2f) + 4) };
        Controls.Add(l); return l;
    }
    protected TextBox Caixa(string v, int x, int y, int w)
    {
        var t = new TextBox { Text = v, BackColor = App.Cartao, ForeColor = App.Texto, BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(x, y, w, 28) };
        Controls.Add(t); return t;
    }
    protected Button Botao(string t, int x, int y, int w, Color cor, int h = 40)
    {
        var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = cor, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 10.5f), Bounds = new Rectangle(x, y, w, h), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0; Controls.Add(b); return b;
    }
}

static class EscolherPapel
{
    public static string Perguntar()
    {
        string escolha = "";
        var f = new Janela("TELAR", 460, 250);
        var t = new Label { Text = "TELAR", Font = new Font("Segoe UI Semibold", 20f), ForeColor = App.Texto, Bounds = new Rectangle(24, 18, 400, 44) };
        var s = new Label { Text = "Qual PC é este?", ForeColor = App.Apagado, Bounds = new Rectangle(26, 66, 400, 24) };
        var b1 = new Button { Text = "PC Forte (sala)\nroda os jogos", FlatStyle = FlatStyle.Flat, BackColor = App.Casa, ForeColor = Color.White, Bounds = new Rectangle(24, 104, 200, 110), Font = new Font("Segoe UI Semibold", 11f) };
        var b2 = new Button { Text = "PC da TV\nonde você joga", FlatStyle = FlatStyle.Flat, BackColor = App.Cinza, ForeColor = Color.White, Bounds = new Rectangle(236, 104, 200, 110), Font = new Font("Segoe UI Semibold", 11f) };
        b1.FlatAppearance.BorderSize = 0; b2.FlatAppearance.BorderSize = 0;
        b1.Click += delegate { escolha = "forte"; f.Close(); };
        b2.Click += delegate { escolha = "tv"; f.Close(); };
        f.Controls.AddRange(new Control[] { t, s, b1, b2 });
        f.ShowDialog();
        return escolha;
    }
}

// ---------------- PC Forte (estilo AnyDesk) ----------------
// "Este dispositivo" mostra o nome deste PC. Não existe código: o PC da TV da mesma rede (ou do seu Tailscale)
// conecta sozinho. Fechar a janela deixa o TELAR ligado perto do relógio, senão a TV não consegue conectar.
class TelaForte : Casca
{
    public const string SinalMostrar = "TELAR-PC-Forte-Mostrar";
    readonly Config cfg;
    readonly System.Windows.Forms.Timer vigia = new System.Windows.Forms.Timer { Interval = 1000 };
    readonly System.Windows.Forms.Timer relogioStatus = new System.Windows.Forms.Timer { Interval = 15000 };
    bool motorOk, vigiando, reparando, saindo, podeMostrar, atualizando;
    List<string[]> aparelhos = new List<string[]>();
    Dictionary<string, bool> aparelhoLigado = new Dictionary<string, bool>();
    List<string[]> pcsFora = new List<string[]>(); // ip, nome, "1" = online
    string ipTs = "", ipCasa = "";
    bool driverControle;
    readonly NotifyIcon bandeja;

    public TelaForte(Config c, bool minimizado) : base("TELAR · PC Forte")
    {
        cfg = c;
        podeMostrar = !minimizado;
        Instalacao.IniciarComWindows();
        Heroi("Este dispositivo", Environment.MachineName);
        BotaoHeroi("", "No PC da TV, abra o TELAR e clique neste PC. Conecta sozinho, sem código.").Click += delegate { Ajuda(); };
        // igual ao AnyDesk: Convidar o PC de alguém de outra cidade pelo código que aparece no TELAR de lá
        var bConvidar = new Button { Text = "➦ Convidar", AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Cores.Laranja, BackColor = Cores.Fundo, Font = new Font("Segoe UI", 10f), Cursor = Cursors.Hand, Margin = new Padding(8, 0, 2, 0), Height = 30 };
        bConvidar.FlatAppearance.BorderColor = Cores.Laranja;
        bConvidar.Click += delegate { Convidar(); };
        botoesHeroi.Controls.Add(bConvidar);
        // derruba quem estiver vendo este PC agora (TV ou PC de fora). Ele continua pareado e pode entrar de novo
        var bDesconectar = new Button { Text = "⏏ Desconectar", AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Cores.Fundo, Font = new Font("Segoe UI", 10f), Cursor = Cursors.Hand, Margin = new Padding(8, 0, 2, 0), Height = 30 };
        bDesconectar.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        bDesconectar.Click += delegate { Encerrar(); };
        botoesHeroi.Controls.Add(bDesconectar);
        Heroi("Este dispositivo", Environment.MachineName);
        MarcadorEndereco("Este é o PC Forte. Para jogar, abra o TELAR no PC da TV e clique neste PC.");
        tEndereco.ReadOnly = true; bConectar.Enabled = false;
        Aviso("Pronto. No PC da TV, abra o TELAR e clique neste PC: conecta sozinho, sem código.", Cores.Laranja);

        AbaMudou += delegate { Redesenhar(); };
        AbrirMenu += delegate { MostrarMenu(); };
        DefinirAbas("Status", "Rede de casa", "Fora de casa");

        // perto do relógio: o TELAR continua confirmando o PC da TV mesmo com a janela fechada
        bandeja = new NotifyIcon { Text = "TELAR · PC Forte ligado", Icon = Icon ?? SystemIcons.Application, Visible = true };
        var mb = new ContextMenuStrip();
        mb.Items.Add("Abrir o TELAR", null, delegate { MostrarJanela(); });
        mb.Items.Add("Encerrar a transmissão agora", null, delegate { Encerrar(); });
        mb.Items.Add("Acessar outro PC...", null, delegate { Util.AbrirAcesso(); });
        mb.Items.Add(new ToolStripSeparator());
        mb.Items.Add("Sair do TELAR", null, delegate { Sair(); });
        bandeja.ContextMenuStrip = mb;
        bandeja.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) MostrarJanela(); };

        FormClosing += (s, e) =>
        {
            if (saindo || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true; Esconder();
        };
        FormClosed += delegate { vigia.Stop(); relogioStatus.Stop(); bandeja.Visible = false; bandeja.Dispose(); };
        vigia.Tick += delegate { Vigiar(); };
        relogioStatus.Tick += delegate { if (Visible) Atualizar(); };
        // com a TV (ou um PC de fora) conectada, este PC não entra em suspensão nem apaga a tela;
        // quando desconecta, o Windows volta a suspender normalmente
        // microfone do fone ligado no PC da TV: chega aqui como "Steam Streaming Microphone"
        Microfone.Receber();
        var acordado = new System.Windows.Forms.Timer { Interval = 20000 };
        acordado.Tick += delegate { Motor.ManterAcordado(Motor.AlguemConectadoAgora()); };
        acordado.Start();
        FormClosed += delegate { acordado.Stop(); Motor.ManterAcordado(false); };

        // começa logo que o programa roda, com a janela aberta ou escondida
        var inicio = new System.Windows.Forms.Timer { Interval = 300 };
        inicio.Tick += delegate
        {
            inicio.Stop(); inicio.Dispose();
            Atualizar(); vigia.Start(); relogioStatus.Start();
            AjustarMotorSozinho();
            // monitor desligado no botão: liga o monitor virtual para a TV continuar recebendo imagem
            MonitorVirtual.Vigiar();
            new Thread(() =>
            {
                try { MonitorVirtual.InstalarSeFaltar(cfg); } catch (Exception e) { App.AnotarErro(e); }
                try { SegurancaSeFaltar(); } catch (Exception e) { App.AnotarErro(e); }
            }) { IsBackground = true }.Start();
            // instalado pelo TELAR-Acesso-Remoto.exe: já liga o Tailscale e mostra o link para mandar a quem vai acessar
            if (cfg.Get("forte.ligarTailscale") == "1")
            {
                cfg.Set("forte.ligarTailscale", ""); cfg.Salvar();
                if (Util.IpTailscale() == "") LigarTailscale();
            }
        };
        inicio.Start();
        EscutarOutraJanela();
    }

    // v31: PC Forte que veio de versão antiga pede o "Sim" do Windows uma vez para fechar o firewall do motor
    // (só rede de casa e Tailscale). Recusou: tenta de novo no outro dia
    void SegurancaSeFaltar()
    {
        if (File.Exists(Motor.MarcaSeguranca) || !Motor.Instalado) return;
        DateTime ult;
        if (DateTime.TryParse(cfg.Get("seg.tentou"), CultureInfo.InvariantCulture, DateTimeStyles.None, out ult) && (DateTime.Now - ult).TotalHours < 24) return;
        cfg.Set("seg.tentou", DateTime.Now.ToString("s")); cfg.Salvar();
        // avisa antes: um pedido de administrador que aparece do nada, sem explicação, parece vírus (e a pessoa clica em Não)
        try
        {
            BeginInvoke((Action)(() => bandeja.ShowBalloonTip(15000, "TELAR: ajuste de segurança",
                "O Windows vai pedir permissão uma vez. Clique em Sim: o TELAR passa a aceitar conexões só da rede de casa e do Tailscale.", ToolTipIcon.Info)));
            Thread.Sleep(2500);
        }
        catch { }
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(App.PastaPrograma, "TELAR.exe"), "--seguranca" + Motor.ArgConta()) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
            {
                if (p == null) return;
                p.WaitForExit(2 * 60 * 1000);
                if (p.HasExited && p.ExitCode == 0) { App.Anotar("segurança v31: firewall do motor restrito à rede de casa e ao Tailscale; senha e chave do motor fechadas"); }
            }
        }
        catch { App.Anotar("segurança v31: o Windows não deu permissão (tenta de novo amanhã)"); }
    }

    // aberto pelo Windows (--minimizado): fica só perto do relógio, sem janela e sem botão na barra de tarefas
    protected override void SetVisibleCore(bool value)
    {
        if (!podeMostrar) { value = false; if (!IsHandleCreated) CreateHandle(); }
        base.SetVisibleCore(value);
    }

    void MostrarJanela()
    {
        podeMostrar = true;
        ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate(); BringToFront();
        Atualizar();
    }

    void Esconder()
    {
        Hide();
        if (cfg.Get("forte.avisouRelogio") != "1")
        {
            bandeja.ShowBalloonTip(6000, "O TELAR continua ligado", "Ele fica aqui perto do relógio para o PC da TV conseguir conectar. Para fechar de vez: botão direito no ícone → Sair do TELAR.", ToolTipIcon.Info);
            cfg.Set("forte.avisouRelogio", "1"); cfg.Salvar();
        }
    }

    void Sair()
    {
        if (MessageBox.Show(this, "Fechar o TELAR de vez?\n\nSem ele aberto, o PC da TV não consegue conectar a este PC. Ele abre sozinho de novo quando o Windows ligar.", "TELAR", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        saindo = true; Close();
    }

    // outro TELAR aberto pelo atalho pede para mostrar esta janela
    void EscutarOutraJanela()
    {
        var t = new Thread(() =>
        {
            try
            {
                using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset, SinalMostrar))
                    while (!IsDisposed)
                        if (ev.WaitOne(1000) && !IsDisposed && IsHandleCreated) BeginInvoke((Action)MostrarJanela);
            }
            catch { }
        }) { IsBackground = true };
        t.Start();
    }

    void MostrarMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Convidar o PC de outra cidade (código)...", null, delegate { Convidar(); });
        m.Items.Add("Acessar outro PC (de outra casa ou da rede)", null, delegate { Util.AbrirAcesso(); });
        m.Items.Add("Acesso pela internet (Tailscale)", null, delegate { LigarTailscale(); });
        m.Items.Add("Encerrar a transmissão agora", null, delegate { Encerrar(); });
        m.Items.Add("Atualizar status", null, delegate { Atualizar(); });
        m.Items.Add("Reparar motor (só se der problema)", null, delegate { Preparar(); });
        m.Items.Add("Como usar", null, delegate { Ajuda(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Sair do TELAR", null, delegate { Sair(); });
        m.Show(bMenu, new Point(bMenu.Width - m.Width, bMenu.Height));
    }

    void Ajuda()
    {
        MessageBox.Show(this,
            "Este é o PC Forte: ele roda os jogos e transmite a tela inteira.\n\n" +
            "No PC da TV, abra o TELAR e clique neste PC. Na mesma rede (ou pelo Tailscale) conecta sozinho, sem código.\n\n" +
            "Deixe o TELAR ligado aqui: ele fica perto do relógio e abre sozinho quando o Windows liga.\n\n" +
            "Encerrar a transmissão: pelo menu ☰ ou pelo ícone perto do relógio. A TV continua conectada para jogar de novo depois.",
            "Como usar o TELAR");
    }

    void LigarTailscale()
    {
        MostrarJanela();
        using (var j = new JanelaTailscale()) j.ShowDialog(this);
        Atualizar();
    }

    // chamado fora da janela (vigia): mostra o pedido de acesso igual ao AnyDesk e espera a resposta
    bool PerguntarAcesso(string ip, string quem)
    {
        bool sim = false;
        App.Anotar("  perguntando: " + (quem != "" ? quem : ip));
        try
        {
            Invoke((Action)(() =>
            {
                MostrarJanela();
                using (var j = new JanelaPedido(quem != "" ? quem : ip)) { j.ShowDialog(this); sim = j.Aceitou; }
            }));
        }
        catch (Exception e) { App.Anotar("  erro ao perguntar: " + e.Message); }
        App.Anotar("  resposta: " + (sim ? "aceitou" : "recusou"));
        return sim;
    }

    void Convidar()
    {
        MostrarJanela();
        using (var j = new JanelaConvidar()) j.ShowDialog(this);
        Atualizar();
    }

    void Encerrar()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool ok = Motor.EncerrarTransmissao();
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => Aviso(ok ? "Transmissão encerrada. O PC da TV continua conectado e pode jogar de novo quando quiser." : "Não havia transmissão para encerrar.", Cores.Laranja))); } catch { }
        });
    }

    // na primeira vez depois de uma atualização do TELAR, ajusta o motor sozinho (sem pedir administrador)
    void AjustarMotorSozinho()
    {
        if (!motorOk) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string r = null;
            try { r = Motor.AtualizarAjustes(); } catch (Exception e) { App.AnotarErro(e); }
            if (r == null || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { Aviso(r, Cores.Verde); Atualizar(); })); } catch { }
        });
    }

    void Atualizar()
    {
        motorOk = Motor.Instalado && Motor.Configurado && Motor.Ligado;
        Status(motorOk);
        if (atualizando) return;
        atualizando = true;
        // o que é lento (Tailscale, driver, lista do motor, quem está ligado) roda fora da janela, para ela nunca travar
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var lista = motorOk ? Motor.ListarAparelhos() : new List<string[]>();
                string ts = Util.IpTailscale(), casa = Util.IpLocal();
                // PCs de fora de casa (Tailscale) com o TELAR: Online se o motor de lá responde
                var fora = new List<string[]>();
                if (ts != "")
                {
                    var apelidos = Config.Carregar();
                    foreach (var ipf in Util.IpsTailscale().Where(x => x != ts))
                    {
                        string ap = apelidos.Get("apelido." + ipf), host = Util.NomeTailscale(ipf);
                        bool on = Util.InfoMotor(ipf, 2000) != null;
                        fora.Add(new[] { ipf, ap != "" ? ap + " (" + host + ")" : host, on ? "1" : "0" });
                    }
                }
                bool controle = Util.Rodar(Sis.Sc, "query ViGEmBus", 5000).Contains("ViGEmBus");
                var ligados = new Dictionary<string, bool>();
                foreach (var a in lista) { string ip = IpDoNome(a[0]); if (ip != "") ligados[a[1]] = Util.Ligado(ip); }
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => { aparelhos = lista; aparelhoLigado = ligados; pcsFora = fora; ipTs = ts; ipCasa = casa; driverControle = controle; atualizando = false; Redesenhar(); }));
            }
            catch (Exception e) { atualizando = false; App.AnotarErro(e); }
        });
        Redesenhar();
    }

    // o nome do aparelho guarda o endereço dele: "PC da TV (192.168.3.20)"
    static string IpDoNome(string nome)
    {
        var m = System.Text.RegularExpressions.Regex.Match(nome ?? "", @"\((\d+\.\d+\.\d+\.\d+)\)");
        return m.Success ? m.Groups[1].Value : "";
    }

    void Redesenhar()
    {
        if (!cartoes.Visible || IsDisposed) return;
        cartoes.SuspendLayout();
        LimparCartoes();
        if (abaAtual == 0)
        {
            string motor = !Motor.Instalado ? "Não instalado" : !Motor.Configurado ? "Falta configurar" : Motor.Ligado ? "Ligado e pronto" : "Desligado";
            var cm = NovoCartao("Motor de transmissão", motor, motorOk ? "Tela, áudio e controles" : "Use Reparar motor", motorOk ? Cores.Verde : Cores.Vermelho,
                motorOk ? Cartao.Desenho.Ok : Cartao.Desenho.Desligado);
            cm.Selo = motorOk ? "Online" : "Offline"; cm.CorSelo = motorOk ? Cores.Verde : Color.FromArgb(150, 150, 150);
            cm.Click += delegate { Atualizar(); };
            NovoCartao("Endereço em casa", ipCasa == "" ? "..." : ipCasa, "Conecta sozinho, sem código", Cores.Cartoes[3], Cartao.Desenho.Rede);
            var cf = NovoCartao("Pela internet", ipTs != "" ? ipTs : "Clique para ligar", ipTs != "" ? "Tailscale ligado · outra cidade" : "Tailscale: acesso de outra cidade", Cores.Cartoes[4], Cartao.Desenho.Rede);
            cf.Selo = ipTs != "" ? "Online" : "Desligado"; cf.CorSelo = ipTs != "" ? Cores.Verde : Color.FromArgb(150, 150, 150);
            cf.Click += delegate { LigarTailscale(); };
            NovoCartao("Acessar outro PC", "Abrir", "Controlar o PC de outra pessoa", Cores.Cartoes[2], Cartao.Desenho.Pc).Click += delegate { Util.AbrirAcesso(); };
            NovoCartao("Controle", driverControle ? "Driver instalado" : "Conferindo...", "Xbox e PlayStation na TV", Cores.Cartoes[1], Cartao.Desenho.Controle);
            int online = aparelhos.Count(a => aparelhoLigado.ContainsKey(a[1]) && aparelhoLigado[a[1]]);
            NovoCartao("Aparelhos conectados", aparelhos.Count == 0 ? "nenhum ainda" : aparelhos.Count + (aparelhos.Count == 1 ? " PC da TV" : " PCs da TV") + (online > 0 ? " · " + online + " online" : ""), "Ver, encerrar ou esquecer", Cores.Cartoes[0], Cartao.Desenho.Pc)
                .Click += delegate { EscolherAba(1); };
            NovoCartao("Reparar motor", reparando ? "Reparando..." : "Só se der problema", "Pede administrador", Color.FromArgb(78, 78, 78), Cartao.Desenho.Engrenagem)
                .Click += delegate { Preparar(); };
        }
        else if (abaAtual == 2)
        {
            // fora de casa: os PCs dos amigos que você acessa (clique = entra) e quem acessa este PC de fora
            foreach (var f in pcsFora)
            {
                var pf = f; bool on = pf[2] == "1";
                var c = NovoCartao(pf[1], on ? "Online · clique para acessar" : "Offline (desligado ou sem internet)", "Acesso integral · outra cidade", Cores.DoNome(pf[0]), Cartao.Desenho.Pc);
                c.Selo = on ? "Online" : "Offline"; c.CorSelo = on ? Cores.Verde : Color.FromArgb(150, 150, 150);
                c.Click += delegate { Util.AbrirAcesso(pf[0]); };
            }
            DesenharAparelhos(aparelhos.Where(a => Util.Tailscale(IpDoNome(a[0]))).ToList());
            NovoCartao("Convidar", "+ PC de fora", "Pelo código do TELAR de lá", Color.FromArgb(78, 78, 78), Cartao.Desenho.Rede).Click += delegate { Convidar(); };
            if (ipTs == "") TextoVazio("Ligue o acesso pela internet neste PC: cartão \"Pela internet\" na aba Status.");
        }
        else
        {
            var casa = aparelhos.Where(a => !Util.Tailscale(IpDoNome(a[0]))).ToList();
            DesenharAparelhos(casa);
            if (casa.Count == 0) TextoVazio("Nenhum PC da TV conectado ainda. No PC da TV, abra o TELAR e clique neste PC: conecta sozinho, sem código.");
        }
        cartoes.ResumeLayout();
    }

    void DesenharAparelhos(List<string[]> quais)
    {
        {
            foreach (var a in quais)
            {
                var ap = a;
                bool sabe = aparelhoLigado.ContainsKey(ap[1]), ligado = sabe && aparelhoLigado[ap[1]];
                var c = NovoCartao(ap[0], ligado ? "Online agora" : sabe ? "Offline (desligado ou fora da rede)" : "Conectado a este PC", "Clique para encerrar ou esquecer", Cores.DoNome(ap[1]), Cartao.Desenho.Pc);
                c.Selo = ligado ? "Online" : sabe ? "Offline" : "Pareado"; c.CorSelo = ligado ? Cores.Verde : sabe ? Color.FromArgb(150, 150, 150) : Cores.Laranja;
                var menu = new ContextMenuStrip();
                menu.Items.Add("Encerrar a transmissão agora", null, delegate { Encerrar(); });
                menu.Items.Add("Esquecer este aparelho", null, delegate
                {
                    if (MessageBox.Show(this, "Esquecer \"" + ap[0] + "\"?\n\nSe ele estiver jogando, a transmissão cai. Para voltar, é só clicar neste PC no TELAR da TV: ele conecta sozinho de novo, sem código.", "TELAR", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    Aviso(Motor.Desconectar(ap[1]) ? "\"" + ap[0] + "\" foi esquecido. Ele conecta de novo sozinho quando clicar neste PC." : "Não consegui. Tente Reparar motor.", Cores.Laranja);
                    Atualizar();
                });
                c.ContextMenuStrip = menu;
                c.Click += delegate { menu.Show(Cursor.Position); };
            }
        }
    }

    void Log(string m) { Aviso(m.Trim(), Cores.Laranja); Application.DoEvents(); }

    void Preparar()
    {
        if (reparando) return;
        reparando = true; Redesenhar();
        Motor.Reparar(Log);
        reparando = false;
        Atualizar();
        Aviso(motorOk ? "Motor reparado e ligado." : "O motor não ligou. Rode o TELAR-Setup.exe de novo.", motorOk ? Cores.Verde : Cores.Vermelho);
    }

    // a cada segundo confere se algum PC da TV pediu para conectar e confirma sozinho (rede de casa ou Tailscale)
    void Vigiar()
    {
        if (!motorOk || vigiando) return;
        vigiando = true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string res = null;
            try { res = Motor.ConfirmarPedidos(PerguntarAcesso); } catch (Exception e) { App.AnotarErro(e); }
            if (IsDisposed || !IsHandleCreated) { vigiando = false; return; }
            try
            {
                BeginInvoke((Action)(() =>
                {
                    vigiando = false;
                    if (res == null) return; // ninguém pediu
                    if (res == "") { Aviso("Aparelho conectado às " + DateTime.Now.ToString("HH:mm") + ". Ele já pode entrar quando quiser.", Cores.Verde); Atualizar(); }
                    else Aviso(res, Cores.Vermelho);
                }));
            }
            catch { vigiando = false; }
        });
    }
}


// ---------------- monitor virtual: a TV continua recebendo imagem com o monitor do PC desligado ----------------
// Quando o monitor é desligado no botão, o Windows fica sem nenhuma tela e o motor não tem o que transmitir.
// O TELAR traz dentro dele o Virtual Display Driver (código aberto, assinado pela SignPath Foundation) e:
//  - instala uma vez como administrador (--instalar-tela);
//  - liga o monitor virtual só quando não sobra nenhuma tela ligada, e desliga quando o monitor de verdade volta.
static class MonitorVirtual
{
    public static string Dir { get { return Path.Combine(App.ProgramFiles, "TELAR", "tela"); } }
    const string HwId = @"Root\MttVDD";

    public static bool Instalada()
    {
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT HardwareID FROM Win32_PnPEntity WHERE PNPClass='Display'"))
                foreach (ManagementObject o in q.Get())
                {
                    var ids = o["HardwareID"] as string[];
                    if (ids != null && ids.Any(i => i.Equals(HwId, StringComparison.OrdinalIgnoreCase))) return true;
                }
        }
        catch { }
        return false;
    }

    static string Xml()
    {
        // 1440p primeiro: é a resolução que o Windows escolhe para o monitor virtual
        return "<?xml version='1.0' encoding='utf-8'?>\r\n<vdd_settings>\r\n" +
            "  <monitors><count>1</count></monitors>\r\n  <gpu><friendlyname>default</friendlyname></gpu>\r\n" +
            "  <global><g_refresh_rate>60</g_refresh_rate><g_refresh_rate>120</g_refresh_rate></global>\r\n" +
            "  <resolutions>\r\n" +
            "    <resolution><width>2560</width><height>1440</height><refresh_rate>120</refresh_rate></resolution>\r\n" +
            "    <resolution><width>1920</width><height>1080</height><refresh_rate>120</refresh_rate></resolution>\r\n" +
            "    <resolution><width>3840</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>\r\n" +
            "  </resolutions>\r\n" +
            "  <logging><SendLogsThroughPipe>false</SendLogsThroughPipe><logging>false</logging><debuglogging>false</debuglogging></logging>\r\n" +
            "  <colour><SDR10bit>false</SDR10bit><HDRPlus>false</HDRPlus><ColourFormat>RGB</ColourFormat></colour>\r\n" +
            "  <cursor><HardwareCursor>true</HardwareCursor><CursorMaxX>128</CursorMaxX><CursorMaxY>128</CursorMaxY><AlphaCursorSupport>true</AlphaCursorSupport><XorCursorSupportLevel>2</XorCursorSupportLevel></cursor>\r\n" +
            "  <edid><CustomEdid>false</CustomEdid><CustomDisplayId>false</CustomDisplayId><PreventSpoof>false</PreventSpoof><EdidCeaOverride>false</EdidCeaOverride></edid>\r\n" +
            "  <iddcx><D3D12SwapChain>true</D3D12SwapChain><VirtualI2c>false</VirtualI2c><StaticDesktopReencodeFrameCount>0</StaticDesktopReencodeFrameCount></iddcx>\r\n" +
            "</vdd_settings>\r\n";
    }

    // como administrador: copia o driver (que vem dentro do TELAR.exe), cria o aparelho e instala
    public static string InstalarAdmin()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            foreach (var n in new[] { "MttVDD.dll", "MttVDD.inf", "MttVDD.cat" })
                using (var s = asm.GetManifestResourceStream("tela." + n))
                {
                    if (s == null) return "Monitor virtual: arquivos não encontrados nesta versão";
                    using (var o = File.Create(Path.Combine(Dir, n))) s.CopyTo(o);
                }
            File.WriteAllText(Path.Combine(Dir, "vdd_settings.xml"), Xml(), new UTF8Encoding(false));
            using (var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver"))
                k.SetValue("VDDPATH", Dir);
            if (Instalada()) return "Monitor virtual já instalado";
            // apaga o aparelho quebrado da v13-v16 (id gravado letra por letra, sem driver)
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT DeviceID, HardwareID FROM Win32_PnPEntity WHERE DeviceID LIKE 'ROOT\\\\DISPLAY\\\\%'"))
                    foreach (ManagementObject o in q.Get())
                    {
                        var ids = o["HardwareID"] as string[];
                        if (ids != null && ids.Length > 1 && ids[0].Length == 1)
                            Util.RodarCodigo(Sis.Pnputil, "/remove-device \"" + o["DeviceID"] + "\"", 30000);
                    }
            }
            catch { }

            var cls = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
            IntPtr set = SetupDiCreateDeviceInfoList(ref cls, IntPtr.Zero);
            if (set == new IntPtr(-1)) return "Monitor virtual: falhou (lista " + Marshal.GetLastWin32Error() + ")";
            try
            {
                var d = new SP_DEVINFO_DATA(); d.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiCreateDeviceInfo(set, "Display", ref cls, null, IntPtr.Zero, 1, ref d)) return "Monitor virtual: falhou (criar " + Marshal.GetLastWin32Error() + ")";
                var hw = Encoding.Unicode.GetBytes(HwId + "\0\0");
                if (!SetupDiSetDeviceRegistryProperty(set, ref d, 1, hw, hw.Length)) return "Monitor virtual: falhou (id " + Marshal.GetLastWin32Error() + ")";
                if (!SetupDiCallClassInstaller(0x19, set, ref d)) return "Monitor virtual: falhou (registrar " + Marshal.GetLastWin32Error() + ")";
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            bool reiniciar;
            if (!UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, HwId, Path.Combine(Dir, "MttVDD.inf"), 1, out reiniciar))
                return "Monitor virtual: o driver não instalou (" + Marshal.GetLastWin32Error() + ")";
            return "Monitor virtual instalado (a TV recebe imagem com o monitor desligado)";
        }
        catch (Exception e) { return "Monitor virtual: " + e.Message; }
    }

    public static int InstalarComoAdmin()
    {
        // o mesmo "Sim" do Windows também libera o microfone do PC da TV no firewall
        try { Microfone.LiberarFirewall(); } catch { }
        string r = InstalarAdmin();
        // v31: não grava mais o resultado na pasta temporária do usuário (ninguém lia esse arquivo, e gravar ali como
        // administrador deixava outro programa apontar a gravação para um arquivo do sistema)
        // o monitor virtual acabou de aparecer ligado: se o monitor de verdade está ligado, tira o virtual da área de trabalho
        try { Ajustar(); } catch { }
        return r.Contains("instalado") ? 0 : 1;
    }

    // PC Forte que veio de versão antiga: pede o "Sim" do Windows uma vez (se recusar, tenta de novo no outro dia)
    public static void InstalarSeFaltar(Config cfg)
    {
        if (Instalada()) return;
        DateTime ult;
        if (DateTime.TryParse(cfg.Get("tela.tentou"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out ult) && (DateTime.Now - ult).TotalHours < 24) return;
        cfg.Set("tela.tentou", DateTime.Now.ToString("s")); cfg.Salvar();
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(App.PastaPrograma, "TELAR.exe"), "--instalar-tela") { UseShellExecute = true, Verb = "runas" }))
                if (p != null) p.WaitForExit(5 * 60 * 1000);
            App.Anotar("monitor virtual: " + (Instalada() ? "instalado" : "não instalou"));
        }
        catch { App.Anotar("monitor virtual: o Windows não deu permissão"); }
    }

    public static void Remover()
    {
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT DeviceID, HardwareID FROM Win32_PnPEntity WHERE PNPClass='Display'"))
                foreach (ManagementObject o in q.Get())
                {
                    var ids = o["HardwareID"] as string[];
                    if (ids != null && ids.Any(i => i.Equals(HwId, StringComparison.OrdinalIgnoreCase)))
                        Util.RodarCodigo(Sis.Pnputil, "/remove-device \"" + o["DeviceID"] + "\"", 30000);
                }
        }
        catch { }
    }

    // vigia (no PC Forte, a cada 3 s): monitor de verdade sumiu -> liga o virtual; voltou -> desliga o virtual
    public static void Vigiar()
    {
        new Thread(() =>
        {
            while (true)
            {
                try { Ajustar(); } catch (Exception e) { App.AnotarErro(e); Thread.Sleep(60000); }
                Thread.Sleep(3000);
            }
        }) { IsBackground = true, Name = "TELAR-tela" }.Start();
    }

    static bool? ultimoVirtual;
    static DateTime fisicaDesde = DateTime.MinValue;

    // v27: medido em 05/12 às 13:03: o LG apareceu e sumiu 3 vezes em 26 s durante o jogo, e a cada troca o motor reinicia a captura
    // (travada de ~1/4 s e pacotes descartados). Com alguém jogando, só devolve a imagem ao LG depois de 15 s seguidos ligado
    static bool FisicaFirme(bool ligada)
    {
        if (!ligada) { fisicaDesde = DateTime.MinValue; return false; }
        if (fisicaDesde == DateTime.MinValue) fisicaDesde = DateTime.Now;
        double s = (DateTime.Now - fisicaDesde).TotalSeconds;
        return s >= 15 || (s >= 3 && !EmUso());
    }

    public static void Ajustar()
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out np, out nm) != 0) return;
        var paths = new PATH[np]; var modes = new MODE[nm];
        if (QueryDisplayConfig(QDC_ALL_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return;
        bool fisicaAtiva = false, fisicaLigada = false, virtualAtivo = false; int virtualLivre = -1;
        for (int i = 0; i < np; i++)
        {
            bool ativo = (paths[i].flags & 1) != 0, virt = Virtual(paths[i]);
            if (virt) { if (ativo) virtualAtivo = true; else if (paths[i].targetAvailable != 0 && virtualLivre < 0) virtualLivre = i; }
            else { if (ativo) fisicaAtiva = true; if (paths[i].targetAvailable != 0) fisicaLigada = true; }
        }
        if (!fisicaLigada || fisicaAtiva) FisicaFirme(false);
        if (virtualAtivo && fisicaAtiva)
        {
            // monitor de verdade ligado: tira o virtual (as janelas não vão parar numa tela invisível)
            var ficam = new List<PATH>();
            for (int i = 0; i < np; i++) if ((paths[i].flags & 1) != 0 && !Virtual(paths[i])) ficam.Add(paths[i]);
            int r = SetDisplayConfig((uint)ficam.Count, ficam.ToArray(), nm, modes, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
            Mudou(false, r);
        }
        else if (virtualAtivo && !fisicaAtiva && fisicaLigada && FisicaFirme(true))
        {
            // v25: monitor de verdade ligado mas apagado no Windows (ex.: o PC iniciou só com o virtual): devolve a imagem a ele.
            // Gravar no Windows faz a próxima inicialização já começar no monitor de verdade
            int r = -1;
            for (int i = 0; i < np && r != 0; i++)
            {
                if (Virtual(paths[i]) || paths[i].targetAvailable == 0) continue;
                var p = paths[i];
                p.flags = 1; p.sourceModeIdx = 0xFFFFFFFF; p.targetModeIdx = 0xFFFFFFFF;
                r = SetDisplayConfig(1, new[] { p }, 0, null, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
            }
            // se não deu, estende (as duas ligadas) e na próxima volta o virtual sai pelo caso de cima
            if (r != 0) r = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
            Mudou(false, r);
        }
        else if (!fisicaAtiva && !virtualAtivo && virtualLivre >= 0 && EmUso())
        {
            // nenhuma tela ligada (monitor desligado no botão): liga o monitor virtual para a TV continuar recebendo imagem.
            // v25: não grava no Windows, para o PC não iniciar só com o monitor virtual (tela preta no monitor ao ligar)
            var p = paths[virtualLivre];
            p.flags = 1; p.sourceModeIdx = 0xFFFFFFFF; p.targetModeIdx = 0xFFFFFFFF;
            int r = SetDisplayConfig(1, new[] { p }, 0, null, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES);
            if (r != 0) r = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
            Mudou(true, r);
        }
        else ultimoVirtual = virtualAtivo;
        // o Windows liga o monitor virtual a 60 Hz: o motor captura a 60 e a TV nunca recebe 120 FPS (medido: 60-86 FPS).
        // Deixa na maior taxa que ele oferece em 2560x1440 (120 Hz)
        if (virtualAtivo || (!fisicaAtiva && virtualLivre >= 0 && ultimoVirtual == true)) Tela.MaiorHzNoMonitorVirtual();
    }

    // v25: o monitor virtual só entra com o PC Forte em uso pela TV: transmissão rolando, o PC da TV acabou de medir o Wi-Fi
    // para abrir o jogo, ou o motor acabou de receber um pedido de jogo (ele testa o codificador a cada pedido)
    static bool EmUso()
    {
        if ((DateTime.Now - TesteRede.UltimoPedido).TotalSeconds < 120) return true;
        try
        {
            string txt;
            using (var fs = new FileStream(Path.Combine(App.MotorDir, "config", "sunshine.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > 4000000) fs.Seek(-4000000, SeekOrigin.End);
                using (var r = new StreamReader(fs)) txt = r.ReadToEnd();
            }
            if (txt.LastIndexOf("CLIENT CONNECTED") > txt.LastIndexOf("CLIENT DISCONNECTED")) return true;
            int i = txt.LastIndexOf("Testing for available encoders");
            if (i < 0) return false;
            int a = txt.LastIndexOf('[', i);
            DateTime quando;
            return a >= 0 && i - a < 40 && DateTime.TryParseExact(txt.Substring(a + 1, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out quando)
                && (DateTime.Now - quando).TotalSeconds < 120;
        }
        catch { return false; }
    }

    static void Mudou(bool virt, int r)
    {
        if (ultimoVirtual == virt && r != 0) return; // não enche o registro repetindo a mesma falha
        ultimoVirtual = virt;
        App.Anotar((virt ? "monitor desligado: liguei o monitor virtual" : "monitor ligado: desliguei o monitor virtual") + (r == 0 ? "" : " (falhou: " + r + ")"));
    }

    static readonly Dictionary<string, bool> cache = new Dictionary<string, bool>();
    static bool Virtual(PATH p)
    {
        string chave = p.targetAdapterLow + ":" + p.targetAdapterHigh + ":" + p.targetId;
        bool v;
        if (cache.TryGetValue(chave, out v)) return v;
        var n = new TARGET_NAME();
        n.type = 2; n.size = Marshal.SizeOf(typeof(TARGET_NAME)); n.adapterLow = p.targetAdapterLow; n.adapterHigh = p.targetAdapterHigh; n.id = p.targetId;
        if (DisplayConfigGetDeviceInfo(ref n) != 0) return false;
        var a = new ADAPTER_NAME();
        a.type = 4; a.size = Marshal.SizeOf(typeof(ADAPTER_NAME)); a.adapterLow = p.targetAdapterLow; a.adapterHigh = p.targetAdapterHigh;
        string adaptador = DisplayConfigGetDeviceInfo(ref a) == 0 ? a.path ?? "" : "";
        v = (n.devicePath ?? "").IndexOf("MTT", StringComparison.OrdinalIgnoreCase) >= 0 || adaptador.IndexOf("MttVDD", StringComparison.OrdinalIgnoreCase) >= 0
            || adaptador.IndexOf("ROOT#DISPLAY", StringComparison.OrdinalIgnoreCase) >= 0;
        cache[chave] = v;
        return v;
    }

    public static string Descrever()
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out np, out nm) != 0) return "?";
        var paths = new PATH[np]; var modes = new MODE[nm];
        if (QueryDisplayConfig(QDC_ALL_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return "?";
        var sb = new StringBuilder();
        for (int i = 0; i < np; i++)
        {
            if (paths[i].targetAvailable == 0 && (paths[i].flags & 1) == 0) continue;
            var n = new TARGET_NAME(); n.type = 2; n.size = Marshal.SizeOf(typeof(TARGET_NAME)); n.adapterLow = paths[i].targetAdapterLow; n.adapterHigh = paths[i].targetAdapterHigh; n.id = paths[i].targetId;
            DisplayConfigGetDeviceInfo(ref n);
            var a = new ADAPTER_NAME(); a.type = 4; a.size = Marshal.SizeOf(typeof(ADAPTER_NAME)); a.adapterLow = paths[i].targetAdapterLow; a.adapterHigh = paths[i].targetAdapterHigh;
            DisplayConfigGetDeviceInfo(ref a);
            sb.AppendLine(((paths[i].flags & 1) != 0 ? "ATIVO  " : "livre  ") + (Virtual(paths[i]) ? "[virtual] " : "") + n.friendly + " | " + n.devicePath + " | " + a.path);
        }
        return sb.ToString();
    }

    const uint QDC_ALL_PATHS = 1;
    const uint SDC_APPLY = 0x80, SDC_USE_SUPPLIED = 0x20, SDC_ALLOW_CHANGES = 0x400, SDC_SAVE_TO_DATABASE = 0x200, SDC_TOPOLOGY_EXTEND = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    struct PATH
    {
        public uint sourceAdapterLow; public int sourceAdapterHigh; public uint sourceId; public uint sourceModeIdx; public uint sourceStatus;
        public uint targetAdapterLow; public int targetAdapterHigh; public uint targetId; public uint targetModeIdx; public uint outputTechnology;
        public uint rotation; public uint scaling; public uint refreshNum; public uint refreshDen; public uint scanLine; public int targetAvailable; public uint targetStatus;
        public uint flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MODE { public uint infoType; public uint id; public uint adapterLow; public int adapterHigh; public ulong u0, u1, u2, u3, u4, u5; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TARGET_NAME
    {
        public int type; public int size; public uint adapterLow; public int adapterHigh; public uint id;
        public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendly;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ADAPTER_NAME
    {
        public int type; public int size; public uint adapterLow; public int adapterHigh; public uint id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string path;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH[] paths, ref uint numModes, [Out] MODE[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, [In] PATH[] paths, uint numModes, [In] MODE[] modes, uint flags);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME r);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref ADAPTER_NAME r);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiCreateDeviceInfo(IntPtr set, string name, ref Guid classGuid, string desc, IntPtr hwnd, int flags, ref SP_DEVINFO_DATA d);
    // versão W (Unicode): a versão A gravava o id letra por letra ("R","o","o","t"...) e o driver não achava o aparelho
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiSetDeviceRegistryPropertyW")] static extern bool SetupDiSetDeviceRegistryProperty(IntPtr set, ref SP_DEVINFO_DATA d, int prop, byte[] buf, int size);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiCallClassInstaller(int fn, IntPtr set, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr hwnd, string hwid, string inf, int flags, out bool reboot);
}