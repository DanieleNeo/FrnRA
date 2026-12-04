using FrnRA.Common;
using FrnRA.Messages;
using FrnRA.Utils;
using MQTTnet;
using MQTTnet.Protocol;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Comunication
{
    public abstract class Base
    {

        public enum eAvailabilityType
        {
            General,
            Started,
            SingleSensor
        }

        protected MqttOptions _mqttOptions;
        protected CancellationTokenSource _cts;

        protected MqttClientOptionsBuilder _builder;
        protected MqttClientOptions _options;
        protected IMqttClient _client;

        private readonly ConcurrentDictionary<string, byte> _subscribedTopics = new();
        private readonly object _reconnectLock = new();
        private Task _reconnectLoopTask;
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private TaskCompletionSource<bool> _firstConnectedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Base(MqttOptions mqttOptions, CancellationTokenSource cts)
        {
            _mqttOptions = mqttOptions;
            _cts = cts;

            var mqttFactory = new MqttClientFactory();

            var tlsOptions = new MqttClientTlsOptions
            {
                UseTls = mqttOptions.UseTls,
                IgnoreCertificateChainErrors = true,
                IgnoreCertificateRevocationErrors = true,
                AllowUntrustedCertificates = true,
                CertificateValidationHandler = context =>
                {
                    // Accetta tutti i certificati (anche self-signed)
                    return true;
                }
            };

            _builder = new MqttClientOptionsBuilder()
#if DEBUG
               .WithClientId(Guid.NewGuid().ToString())
#else
               .WithClientId(Environment.MachineName.ToString())
#endif
               .WithTcpServer(mqttOptions.Host, mqttOptions.Port)
               //.WithProtocolVersion(MqttProtocolVersion.V311)
               .WithTlsOptions(tlsOptions)
               .WithCleanSession(false)
               .WithKeepAlivePeriod(TimeSpan.FromSeconds(mqttOptions.KeepAliveSeconds))
               .WithCredentials(mqttOptions.Username, mqttOptions.Password);


            _client = mqttFactory.CreateMqttClient();
            _client.ApplicationMessageReceivedAsync += ApplicationMessageReceivedAsync;
            _client.ConnectedAsync += OnConnectedAsync;
            _client.DisconnectedAsync += async e =>
            {
                // Se si disconnette mentre il servizio è in esecuzione, parte (o continua) il reconnect loop
                if (_cts.IsCancellationRequested)
                    return;

                StartReconnectLoop();
                await Task.CompletedTask;
            };
        }

        public bool IsConnected => _client.IsConnected;

        protected virtual async Task OnConnectedAsync(MqttClientConnectedEventArgs args)
        {
            foreach (var topic in _subscribedTopics.Keys)
            {
                await SubscribeConnectedAsync(topic);
            }
        }

        protected abstract Task ApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args);

        private void StartReconnectLoop()
        {
            lock (_reconnectLock)
            {
                if (_reconnectLoopTask != null || _cts.IsCancellationRequested)
                    return;

                _reconnectLoopTask = Task.Run(ReconnectAsync);
            }
        }

        private async Task ReconnectAsync()
        {
            var delay = TimeSpan.FromSeconds(1);
            try
            {
                while (!_client.IsConnected && !_cts.IsCancellationRequested)
                {
                    try
                    {
                        await TryConnectOnceAsync(_cts.Token).ConfigureAwait(false);
                    }
                    catch (MQTTnet.Exceptions.MqttCommunicationException e)
                    {
                        Logger.Log(Logger.eLog.WARNING, "Riconnessione MQTT non riuscita; nuovo tentativo in attesa", e);
                    }

                    if (!_client.IsConnected)
                    {
                        await Task.Delay(delay, _cts.Token).ConfigureAwait(false);
                        delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
                    }
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                // Arresto richiesto.
            }
            finally
            {
                lock (_reconnectLock)
                {
                    _reconnectLoopTask = null;
                    if (!_client.IsConnected)
                        StartReconnectLoop();
                }
            }
        }

        public virtual async Task ConnectAsync(TimeSpan timeout)
        {
            try
            {
                if (_options == null)
                    _options = _builder.Build();

                using var timeoutCts = new CancellationTokenSource(timeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, timeoutCts.Token);

                try
                {
                    // avvio: prova a connetterti e se fallisce parte il loop
                    await TryConnectOnceAsync(linked.Token).ConfigureAwait(false);
                }
                catch { }

                if (!_client.IsConnected)
                    StartReconnectLoop();

                await _firstConnectedTcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);

            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la connessione al server", e);
            }
        }

        private async Task TryConnectOnceAsync(CancellationToken ct)
        {
            await _connectLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_client.IsConnected) return;
                Logger.Log(Logger.eLog.DEBUG, "Tentativo di connessione al Broker MQTT");

                await _client.ConnectAsync(_options, ct).ConfigureAwait(false);
                if (_client.IsConnected)
                {
                    _firstConnectedTcs.TrySetResult(true);
                    Logger.Log(Logger.eLog.INFO, "Connesso al Broker MQTT");
                }
            }
            finally
            {
                _connectLock.Release();
            }
        }

        public virtual async Task Disconnect()
        {
            try
            {
                Logger.Log(Logger.eLog.INFO, "Disconnessione dal Broker MQTT");
                await _client.DisconnectAsync();
                //await _Client.SubscribeAsync("Commands/" + Environment.MachineName.ToString());
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la connessione al server", e);
            }
        }

        protected void RegisterSubscription(string topic) => _subscribedTopics.TryAdd(topic, 0);

        public Task Subscribe(string topic)
        {
            RegisterSubscription(topic);
            return _client.IsConnected ? SubscribeConnectedAsync(topic) : Task.CompletedTask;
        }

        private async Task SubscribeConnectedAsync(string topic)
        {
            try
            {
                await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(topic)
                    .Build());
                Logger.Log(Logger.eLog.INFO, "Sottoscritto al topic {0}", topic);
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la sottoscrizione al topic server", e);
            }
        }

        public async Task Unsubscribe(string topic)
        {
            _subscribedTopics.TryRemove(topic, out _);
            try
            {
                await _client.UnsubscribeAsync(topic);
                Logger.Log(Logger.eLog.INFO, "Cancellata la sottoscrizione al topic {0}", topic);
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la cancellazione della sottoscrizione al topic server", e);
            }
        }

        protected async Task<bool> Publish(string topic, string payload, bool retain = false, CancellationToken ct = default)
        {
            try
            {
                var message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(payload)
                    .WithRetainFlag(retain)
                    .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build();
                await _client.PublishAsync(message, ct);
                Logger.Log(Logger.eLog.DEBUG, $"Messaggio pubblicato su {message.Topic}, payload: {((payload.Length < 20) ? payload : payload.Substring(0, 20))}, retain: {retain} ");
                return true;
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la pubblicazione del messaggio server", e);
                return false;
            }
        }

        protected async Task Publish(string topic, byte[] payload, bool retain = false, CancellationToken ct = default)
        {
            try
            {
                var message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(payload)
                    .WithRetainFlag(retain)
                    .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build();
                await _client.PublishAsync(message, ct);
                Logger.Log(Logger.eLog.DEBUG, "Messaggio pubblicato {0}", message.Topic);
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante la pubblicazione del messaggio server", e);
            }
        }

        public async Task PublishDeviceAvailability(Abstract device, string payload, eAvailabilityType availabilityType = eAvailabilityType.General)
        {
            string topic = availabilityType switch
            {
                eAvailabilityType.General => device.availability_topic.topic,
                eAvailabilityType.Started => device.availability_started_topic.topic,
                eAvailabilityType.SingleSensor => device.availability_sensor_topic.topic,
                _ => device.availability_topic.topic,
            };

            if (availabilityType == eAvailabilityType.General)
                await Publish(topic, payload, true);
            else
                await PublishRetainedState(topic, payload);
        }

        public async Task PublishControlCommand(Messages.Control.Data command)
        {
            await Publish(command.Topic, command.Payload, command.Retain);
        }

        public async Task PublishCommand(Messages.Command message)
        {
            await Publish(message.command_topic, message.payload, false);
        }

        public async Task PublishCommandState(Messages.IState message)
        {
            await PublishRetainedState(message.state_topic, message.payload);
        }

        protected virtual Task PublishRetainedState(string topic, string payload) => Publish(topic, payload, true);

    }
}
