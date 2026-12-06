using FrnRA.Common;
using FrnRA.Messages;
using FrnRA.Messages.Control;
using FrnRA.Utils;
using MQTTnet;
using Newtonsoft.Json;
using System.Collections.Concurrent;
using System.ComponentModel.Design;
using System.Text;

namespace FrnRA.Comunication
{
    public class Server : Base
    {

        public sealed class PresenceState
        {
            public string ClientId { get; set; } = "";
            public string Status { get; set; } = "offline";
            public long Timestamp { get; set; }
            public bool SupportsFrnNet { get; set; }
        }

        public event Action<string> OnClientConnected;
        public event Func<string, bool, Task> OnClientConnectionStateChanged;
        public event Func<Task> OnBrokerConnected;

        readonly ConcurrentDictionary<string, PresenceState> _states = new();

        public Server(MqttOptions mqttOptions, CancellationTokenSource cts) : base(mqttOptions, cts)
        {
            RegisterSubscription("frnra/control/presence/+");
            RegisterSubscription("frnra/control/server");
        }

        protected override async Task OnConnectedAsync(MqttClientConnectedEventArgs args)
        {
            _states.Clear();
            await base.OnConnectedAsync(args);
            if (OnBrokerConnected is { } publishDiscovery)
                await publishDiscovery();
        }

        public async Task PublishDiscoveryConfig(Abstract device)
        {
            await Publish(device.DiscoveryTopic, device.DiscoveryPayload, true);
        }

        public Task<bool> RemoveDiscoveryConfig(string topic) => Publish(topic, "", true);

        public bool SupportsFrnNet(string clientId) =>
            _states.TryGetValue(clientId, out var state) && state.SupportsFrnNet;

        public IReadOnlyList<string> GetOnlineClients()
        {
            return _states.Values
                .Where(s => string.Equals(s.Status, "online", StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.ClientId)
                .Select(s => s.ClientId)
                .ToList();
        }

        protected override async Task ApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
        {
            if (args.ApplicationMessage.Topic.StartsWith("frnra/control"))
            {

                var data = JsonConvert.DeserializeObject<Data>(
                    Encoding.UTF8.GetString(
                        args.ApplicationMessage.Payload),
                        new Messages.Converters.JsonMessageConverter());

                var clientId = args.ApplicationMessage.Topic.Split('/').Last();

                switch (data)
                {
                    //
                    // COMANDI
                    //

                    case ClientStart cmd:
                        {
                            Logger.Log(Logger.eLog.INFO, $"Client '{clientId}' avviato");
                            OnClientConnected?.Invoke(cmd.ClientName);
                        }
                        break;

                    case ClientPresence presence:
                        {
                            

                            Logger.Log(Logger.eLog.INFO, $"Presenza client '{clientId}': {presence.status}");

                            var state = new PresenceState
                            {
                                ClientId = clientId,
                                Status = presence.status,
                                Timestamp = presence.ts,
                                SupportsFrnNet = presence.SupportsFrnNet
                            };

                            _states[clientId] = state;

                            if (OnClientConnectionStateChanged is { } publishAvailability)
                                await publishAvailability(clientId, string.Equals(presence.status, "online", StringComparison.OrdinalIgnoreCase));
                        }
                        break;

                    default:
                        Logger.Log(Logger.eLog.WARNING, $"Messaggio di tipo sconosciuto ricevuto dal client '{data.Client}'");
                        break;
                }

            }
            else
            {

            }
        }

    }
}
