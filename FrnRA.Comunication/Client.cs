using FrnRA.Common;
using FrnRA.Messages;
using FrnRA.Messages.Control;
using FrnRA.Utils;
using MQTTnet;
using MQTTnet.Protocol;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace FrnRA.Comunication
{
    public class Client : Base
    {

        public class Instance
        {

            public Instance(string Name)
            {
                this.Name = Name;
                Devices.Add(new Switch(Name, SensorNames.SwitchFRN.Name, SensorNames.SwitchFRN.Type));
                Devices.Add(new Switch(Name, SensorNames.SwitchLOG.Name, SensorNames.SwitchLOG.Type));
                Devices.Add(new Switch(Name, SensorNames.SwitchPTT.Name, SensorNames.SwitchPTT.Type));
                Devices.Add(new Switch(Name, SensorNames.SwitchWatchdog.Name, SensorNames.SwitchWatchdog.Type));
                Devices.Add(new State(Name, SensorNames.StateFRN));
                Devices.Add(new Log(Name, SensorNames.Log));
                Devices.Add(new PhotoCommand(Name, SensorNames.PhotoCommand));
                Devices.Add(new PhotoResult(Name, SensorNames.PhotoResult));
                Devices.Add(new Camera(Name, SensorNames.Camera));
                Devices.Add(new Button(Name, SensorNames.ButtonReboot.Name, SensorNames.ButtonReboot.Type));
            }

            public string Name { get; protected set; }
            public FrnClientKind Kind { get; set; }
            //public System.Diagnostics.Process Process { get; set; }
            public FrnRuntime Runtime { get; } = new FrnRuntime();
            public CameraConfig CameraConfig { get; set; }
            public string PttConfig { get; set; }
            public Command GetCommandFromTopic(string topic)
            {
                return Devices.OfType<Command>().FirstOrDefault(d => d.command_topic == topic);
            }

            public State GetStateFromDesc(string desc)
            {
                return Devices.OfType<State>().FirstOrDefault(d => d.desc == desc);
            }

            public Command GetCommandFromDesc(string desc)
            {
                return Devices.OfType<Command>().FirstOrDefault(d => d.desc == desc);
            }

            public ConcurrentBag<Abstract> Devices { get; protected set; } = new();
        }

        public event Func<Messages.Control.ClientNotify, Task> OnControlNotifyReceived;
        public event Action<Messages.Command> OnCommandReceived;

        ClientConfig _ClientConfig;
        readonly ConcurrentDictionary<string, Instance> _instances = new();
        readonly ReentrantEventGate<Command> _Gate;
        readonly Dictionary<string, string> _retainedStates = new();
        readonly SemaphoreSlim _statePublishLock = new(1, 1);

        public ConcurrentDictionary<string, Instance> Instances
        {
            get { return _instances; }
        }

        public ReentrantEventGate<Command> Gate
        {
            get { return _Gate; }
        }

        public Client(MqttOptions mqttOptions, CancellationTokenSource cts, ClientConfig clientConfig) : base(mqttOptions, cts)
        {

            _ClientConfig = clientConfig;
            _Gate = new ReentrantEventGate<Command>(HandleEventAsync, capacity: 100);
            _Gate.RunAsync(cts.Token);
            RegisterSubscription("frnra/control/client/" + clientConfig.Client);

            var lwt = new Messages.Control.ClientPresence
            {
                Client = clientConfig.Client,
                status = "offline",
                ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };

            _builder
                .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithWillRetain(true)
                .WithWillTopic(lwt.Topic)
                .WithWillPayload(lwt.Payload);
        }

        public async Task DisconnectAsync()
        {
            await _client.DisconnectAsync();
        }

        protected async override Task OnConnectedAsync(MqttClientConnectedEventArgs args)
        {
            await base.OnConnectedAsync(args);

            // Invio messaggio di presenza online
            var presence = new Messages.Control.ClientPresence
            {
                Client = _ClientConfig.Client,
                status = "online",
                SupportsFrnNet = true,
                ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                Retain = true
            };
            await PublishControlCommand(presence);

            await _statePublishLock.WaitAsync();
            try
            {
                foreach (var (topic, payload) in _retainedStates)
                    await base.PublishRetainedState(topic, payload);
            }
            finally
            {
                _statePublishLock.Release();
            }
        }

        protected override async Task PublishRetainedState(string topic, string payload)
        {
            await _statePublishLock.WaitAsync();
            try
            {
                _retainedStates[topic] = payload;
                if (IsConnected)
                    await base.PublishRetainedState(topic, payload);
            }
            finally
            {
                _statePublishLock.Release();
            }
        }

        public override async Task Disconnect()
        {
            // Invio messaggio di presenza offline
            var presence = new Messages.Control.ClientPresence
            {
                Client = _ClientConfig.Client,
                status = "offline",
                ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                Retain = true
            };
            await PublishControlCommand(presence);
            await base.Disconnect();
        }

        protected override async Task ApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
        {
            if (args.ApplicationMessage.Topic.StartsWith("frnra/control/client"))
            {

                /*
                 * MESSAGGI DI CONTROLLO
                 */

                var data = JsonConvert.DeserializeObject<Data>(
                    Encoding.UTF8.GetString(
                        args.ApplicationMessage.Payload),
                        new Messages.Converters.JsonMessageConverter());

                switch (data)
                {
                    //
                    // COMANDI
                    //

                    case ClientNotify cmd:
                        {
                            Logger.Log(Logger.eLog.INFO, $"Notifica dal server: '{cmd.Message}'");
                            if (cmd.Success)
                                foreach (var instance in cmd.FrnDataList)
                                    if (!_instances.ContainsKey(instance.Name))
                                    {
                                        Logger.Log(Logger.eLog.INFO, $"Registro istanza: '{instance.Name}'");
                                        var i = new Instance(instance.Name);
                                        i.CameraConfig = instance.Camera;

                                        // mi sottoscrivo ai topic
                                        foreach (var device in i.Devices.OfType<Command>())
                                        {
                                            await Subscribe(device.command_topic);
                                        }

                                        _instances[instance.Name] = i;
                                    }

                            if (OnControlNotifyReceived is { } applyUpdate)
                                await applyUpdate(cmd);
                        }
                        break;
                    default:
                        Logger.Log(Logger.eLog.WARNING, $"Messaggio di tipo sconosciuto ricevuto");
                        break;
                }
            }
            else
            {
                /*
                 * ALTRI MESSAGGI
                 */

                var topic = args.ApplicationMessage.Topic;
                var payload = (!args.ApplicationMessage.Payload.IsEmpty) ?
                    Encoding.UTF8.GetString(args.ApplicationMessage.Payload) : "";

                payload = payload.Trim();

                // identifica l'entità
                var device = _instances.Select(i => i.Value.GetCommandFromTopic(args.ApplicationMessage.Topic)).FirstOrDefault(d => d != null);
                if (device == null)
                    return;

                device.payload = payload;

                await _Gate.EnqueueAsync(device);
            }
        }

        public async Task PublishCameraImage(Camera message)
        {
            await Publish(message.topic, message.payload, false);
        }

        public async Task PublishAvailabilityStartedState(bool state)
        {
            var payload = state ? "online" : "offline";
            foreach (var instance in _instances.Values)
                await PublishDeviceAvailability(instance.GetStateFromDesc(SensorNames.StateFRN), payload, eAvailabilityType.Started);
        }

        private async Task HandleEventAsync(Command command)
        {
            OnCommandReceived?.Invoke(command);
        }
    }
}
