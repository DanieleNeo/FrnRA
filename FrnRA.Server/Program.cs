// See https://aka.ms/new-console-template for more information

using FrnRA.Common;
using FrnRA.Server;
using FrnRA.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

var builder = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

var configuration = builder.Build();
var mqtt = configuration.GetSection("Mqtt").Get<MqttOptions>();

static Options LoadOptions()
{
#if DEBUG
    var def = new Options(@"c:\tmp\FRN_Config", "*.*", true, 1500,
        new Mqtt("mqtt", 8883, true, "", "", true, 30));
#else
    var def = new Options("/config/FRN", "*.*", true, 750,
        new Mqtt("mqtt", 8883, true, "", "", true, 30));
#endif

    // In Home Assistant add-ons, le opzioni sono qui:
    var optionsPath = "/data/options.json";
    if (!File.Exists(optionsPath))
        return def;

    var json = File.ReadAllText(optionsPath);
    var opt = JsonSerializer.Deserialize<Options>(json, new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    });

    return opt ?? def;
}

var opt = LoadOptions();
if (mqtt == null)
{
    mqtt = new MqttOptions(
        opt.mqtt.host,
        opt.mqtt.port,
        opt.mqtt.use_tls,
        opt.mqtt.username,
        opt.mqtt.password,
        opt.mqtt.clean_session,
        opt.mqtt.keepalive_seconds);
}

var cts = new CancellationTokenSource();

// 1) Ctrl+C (SIGINT in console)
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // evita kill immediato
    Logger.Log(Logger.eLog.INFO, "[SIGNAL] SIGINT (Ctrl+C) ricevuto, arresto...");
    cts.Cancel();
};

// 2) SIGTERM (tipico stop del container) + anche SIGINT, più robusto su Linux
PosixSignalRegistration sigtermReg = null;
PosixSignalRegistration sigintReg = null;

if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
{
    sigtermReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
    {
        // ctx.Cancel = true evita la terminazione immediata e lascia fare shutdown pulito
        ctx.Cancel = true;
        Logger.Log(Logger.eLog.INFO, "[SIGNAL] SIGTERM ricevuto, arresto...");
        cts.Cancel();
    });

    sigintReg = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx =>
    {
        ctx.Cancel = true;
        Logger.Log(Logger.eLog.INFO, "[SIGNAL] SIGINT ricevuto, arresto...");
        cts.Cancel();
    });
}

// 3) Fallback: quando il processo sta uscendo comunque (es. stop forzato)
AppDomain.CurrentDomain.ProcessExit += (_, __) =>
{
    // non fare roba lunga qui: è solo un “ultimo colpo”
    Logger.Log(Logger.eLog.INFO, "[SIGNAL] ProcessExit, arresto...");
    cts.Cancel();
};

Logger.Log(Logger.eLog.INFO, $"Avvio FrnRA Server con opzioni: Path='{opt.path}', Filter='{opt.filter}', IncludeSubdirectories={opt.include_subdirectories}, DebounceMs={opt.debounce_ms}");

// Configurare DI
var serviceProvider = new ServiceCollection()
    .AddSingleton(mqtt)
    .AddSingleton<FrnInstanceManager>()
    .AddSingleton<FrnRA.Comunication.Server>()
    .AddSingleton<Options>(opt)
    .AddSingleton<CancellationTokenSource>(cts)
    .AddOptions()
    .BuildServiceProvider();

var nodeManager = serviceProvider.GetService<FrnInstanceManager>();

try
{
    await nodeManager.Start();

}
catch (TaskCanceledException)
{
    // chiusura normale
    //await nodeManager.Stop();
}
catch (Exception ex)
{
    Logger.Log(Logger.eLog.FATAL, "Errore fatale durante l'avvio del server: " + ex.Message, ex);
}
finally
{
    sigtermReg?.Dispose();
    sigintReg?.Dispose();
    Logger.Log(Logger.eLog.INFO, "FrnRA Server terminato.");
}

