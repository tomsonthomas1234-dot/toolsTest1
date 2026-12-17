// Prova dello spegnimento (S4): una modifica fatta subito prima di spegnere il
// server deve esserci dopo la riaccensione.
//
// La prova di persistenza di sempre aspetta il salvataggio periodico e poi
// uccide il processo: dice che il disco ricorda, non che uno spegnimento pulito
// salva. Qui si spegne come fa Tommaso sul PC, con Ctrl+C, senza aspettare
// niente, e con la sonda ancora dentro: chi sta giocando quando si spegne e'
// proprio il caso che prima perdeva gli ultimi secondi.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Precursori.Shared.Net;

/// <summary>
/// Manda un Ctrl+C vero alla console di un altro processo. Su Windows non c'e'
/// un "kill -INT": ci si stacca dalla propria console, ci si attacca a quella
/// del server e si genera l'evento. Lo riceve tutto quello che sta su quella
/// console (il server e il `dotnet run` che l'ha lanciato), non chi lo manda,
/// che lo ignora. Va fatto da un processo a parte, perche' chi lo manda perde
/// la propria console.
/// </summary>
static class CtrlC
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(uint evento, uint gruppo);

    /// <summary>Il processo staccato: lanciato come `LoadTest ctrlc &lt;pid&gt;`.</summary>
    public static int Manda(int pid)
    {
        FreeConsole();
        if (!AttachConsole((uint)pid)) return 2;
        SetConsoleCtrlHandler(IntPtr.Zero, true);
        bool ok = GenerateConsoleCtrlEvent(0 /* CTRL_C_EVENT */, 0);
        // L'evento arriva agli altri in modo asincrono: staccarsi subito puo'
        // portarselo via prima che parta.
        Thread.Sleep(500);
        FreeConsole();
        return ok ? 0 : 3;
    }

    /// <summary>Lancia `Manda` in un processo senza finestra e ne aspetta l'esito.</summary>
    public static bool MandaDaFuori(int pid)
    {
        var exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(exe, $"ctrlc {pid}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch { } return false; }
        if (p.ExitCode != 0) Console.WriteLine($"  Ctrl+C non mandato (codice {p.ExitCode})");
        return p.ExitCode == 0;
    }
}

static class ProvaSpegnimento
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly string Atteso =
        Path.Combine(Path.GetTempPath(), "precursori-spegnimento.txt");

    /// <summary>
    /// Prepara: zaino vuoto, poi una quantita' di legno che cambia a ogni giro,
    /// e subito Ctrl+C con la sonda ancora collegata. Aspetta che il server esca
    /// da solo e dice in quanto.
    /// </summary>
    public static bool Prepara(string token, string host, int port)
    {
        File.Delete(Atteso);
        var server = Process.GetProcessesByName("Precursori.GameServer");
        if (server.Length != 1)
        {
            Console.WriteLine($"  FALLITA: servono un solo server acceso, ce ne sono {server.Length}");
            return false;
        }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        s.Admin("clearinv");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 0, 10))
        {
            Console.WriteLine("  FALLITA: non sono riuscito a svuotare lo zaino");
            return false;
        }

        // Una quantita' diversa a ogni giro: un valore fisso potrebbe essere
        // rimasto dal giro prima, e la prova passerebbe senza salvare niente.
        int legno = 11 + (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond % 80);
        s.Admin($"give Wood {legno}");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == legno, 10))
        {
            Console.WriteLine($"  FALLITA in preparazione: legno {s.Quanti(ItemType.Wood)}, atteso {legno}");
            return false;
        }
        File.WriteAllText(Atteso, legno.ToString(Inv));

        // Subito, senza aspettare il salvataggio periodico.
        var orologio = Stopwatch.StartNew();
        if (!CtrlC.MandaDaFuori(server[0].Id))
        {
            Console.WriteLine("  FALLITA: non sono riuscito a mandare Ctrl+C al server");
            return false;
        }
        bool uscito = server[0].WaitForExit(30_000);
        Console.WriteLine($"  legno {legno} dato, Ctrl+C con la sonda dentro: " +
                          (uscito ? $"server uscito da solo in {orologio.Elapsed.TotalSeconds:F1} s"
                                  : "il server NON e' uscito entro 30 s"));
        if (!uscito) Console.WriteLine("  FALLITA: lo spegnimento deve stare dentro i 30 s di Docker");
        return uscito;
    }

    // In Docker (S4b) a spegnere e' `docker compose stop`, cioe' il SIGTERM al
    // server, e lo manda regole-docker.ps1: la sonda non vede il processo. Si
    // parlano con due file: "pronto" quando il legno e' dato, "fine" quando il
    // container e' fermo.
    public static readonly string Pronto =
        Path.Combine(Path.GetTempPath(), "precursori-spegnimento-pronto.txt");
    public static readonly string Fine =
        Path.Combine(Path.GetTempPath(), "precursori-spegnimento-fine.txt");

    /// <summary>
    /// Prepara in Docker: zaino vuoto, legno che cambia a ogni giro, poi dice
    /// "pronto" e resta collegata finche' lo script non ha fermato il container
    /// (al massimo 90 s). Chi sta giocando quando si spegne e' il caso da provare.
    /// </summary>
    public static bool PreparaDocker(string token, string host, int port)
    {
        File.Delete(Atteso);
        File.Delete(Pronto);
        File.Delete(Fine);

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        s.Admin("clearinv");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 0, 10))
        {
            Console.WriteLine("  FALLITA: non sono riuscito a svuotare lo zaino");
            return false;
        }

        int legno = 11 + (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond % 80);
        s.Admin($"give Wood {legno}");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == legno, 10))
        {
            Console.WriteLine($"  FALLITA in preparazione: legno {s.Quanti(ItemType.Wood)}, atteso {legno}");
            return false;
        }
        File.WriteAllText(Atteso, legno.ToString(Inv));
        File.WriteAllText(Pronto, legno.ToString(Inv));
        Console.WriteLine($"  legno {legno} dato, la sonda resta dentro mentre si ferma il container");

        // Si resta collegati (Attendi tiene vivo il collegamento) finche' lo
        // script non scrive "fine".
        bool finito = s.Attendi(() => File.Exists(Fine), 90);
        File.Delete(Fine);
        if (!finito) Console.WriteLine("  FALLITA: lo script non ha detto di aver fermato il container entro 90 s");
        return finito;
    }

    /// <summary>Verifica: rientra e trova il legno di prima dello spegnimento.</summary>
    public static bool Verifica(string token, string host, int port)
    {
        if (!File.Exists(Atteso)) { Console.WriteLine("  FALLITA: non c'e' traccia del legno dato"); return false; }
        int atteso = int.Parse(File.ReadAllText(Atteso).Trim(), Inv);

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' rientrata in gioco"); return false; }
        s.Attendi(() => s.Quanti(ItemType.Wood) == atteso, 10);
        int legno = s.Quanti(ItemType.Wood);
        Console.WriteLine($"  dopo la riaccensione: legno {legno} (era {atteso})");
        if (legno != atteso) { Console.WriteLine("  FALLITA: il legno dato prima di spegnere non c'e'"); return false; }
        return true;
    }
}
