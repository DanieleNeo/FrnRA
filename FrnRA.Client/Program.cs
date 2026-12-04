using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.CompilerServices;
using System.Diagnostics;
using FrnRA.Common;
using FrnRA.Client;

#if DEBUG

//for (; ; )
//{
//    System.Console.WriteLine("waiting for debugger attach");
//    if (Debugger.IsAttached) break;
//    System.Threading.Thread.Sleep(1000);
//}
#endif

// Legge il file di configurazione

using var cts = new CancellationTokenSource();

Console.CancelKeyPress += (s, e) =>
{
    e.Cancel = true; // evita kill immediato
    cts.Cancel();
};

var builder = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

var configuration = builder.Build();
var mqtt = configuration.GetSection("Mqtt").Get<MqttOptions>()
           ?? throw new InvalidOperationException("Sezione Mqtt mancante");
var clientOptions = configuration.Get<ClientConfig>()
           ?? throw new InvalidOperationException("Client mancante");

// Configurare DI
var serviceProvider = new ServiceCollection()
    .AddSingleton(cts)
    .AddSingleton(mqtt)
    .AddSingleton(clientOptions)
    .AddSingleton<FrnRA.Comunication.Client>()
    .AddSingleton<Main>()
    .BuildServiceProvider();

var client = serviceProvider.GetService<Main>();
await client.Start();

try
{
    await Task.Delay(Timeout.Infinite, cts.Token);
}
catch (TaskCanceledException)
{
    // chiusura normale
    await client.SendStartedState(false);
}