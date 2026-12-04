using FrnRA.Common;
using FrnRA.Comunication;
using FrnRA.Messages;
using FrnRA.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using static FrnRA.Server.FrnInstance;

namespace FrnRA.Server
{
    internal class FrnInstanceManager
    {

        Options _opt;
        CancellationTokenSource _cts;
        FrnRA.Comunication.Server _mqtt;

        List<FrnInstance> _instances = new List<FrnInstance>();
        private readonly object _instancesLock = new();
        private readonly HashSet<string> _removedDiscoveryTopics = new();
        private readonly SemaphoreSlim _discoveryLock = new(1, 1);
        string _cachePath = "";
        Channel<UpdatedFile> _ch = Channel.CreateUnbounded<UpdatedFile>();

        public FrnInstanceManager(Options opt, CancellationTokenSource cts, FrnRA.Comunication.Server mqtt)
        {
            _opt = opt;
            _cts = cts;
            this._mqtt = mqtt;
            _cachePath = Path.Combine(_opt.path, "cache");
        }

        public async Task Stop()
        {
            Logger.Log(Logger.eLog.INFO, "Arresto FrnInstanceManager...");
            await _mqtt.Disconnect();
        }

        public async Task Start()
        {

            Logger.Log(Logger.eLog.INFO, "Avvio FrnInstanceManager...");

            Directory.CreateDirectory(_cachePath);
            Directory.CreateDirectory(Path.Combine(_opt.path, "instances"));

            await CreateNodesList();
            _mqtt.OnBrokerConnected += PublishDiscovery;
            _mqtt.OnClientConnectionStateChanged += OnClientConnectionStateChanged;
            _mqtt.OnClientConnected += async (client) => await SendUpdateToClient(client);

            /*
             *  Mi connetto al broker MQTT
             */

            await _mqtt.ConnectAsync(TimeSpan.FromMinutes(5));
            if (!_mqtt.IsConnected)
            {
                Logger.Log(Logger.eLog.FATAL, "Impossibile connettersi al broker MQTT, uscita in corso...");
                _cts.Cancel();
                return;
            }

            using var watcher = new FileSystemWatcher(_opt.path, _opt.filter)
            {
                IncludeSubdirectories = _opt.include_subdirectories,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.DirectoryName
            };

            watcher.Created += (_, e) => Enqueue("CREATED", e.FullPath);
            watcher.Changed += (_, e) => Enqueue("CHANGED", e.FullPath);
            watcher.Deleted += (_, e) => Enqueue("DELETED", e.FullPath);
            watcher.Renamed += (_, e) => Enqueue("RENAMED", e.FullPath, e.OldName);
            watcher.Error += (_, e) =>
            {
                // e.GetException() spesso è InternalBufferOverflowException oppure una IOException
                var ex = e.GetException();
                Logger.Log(Logger.eLog.ERROR, $"[WATCHER ERROR] {ex?.GetType().Name}: {ex?.Message}");

                _ = CreateNodesList();
            };
            watcher.EnableRaisingEvents = true;

            // mi sottoscrivo agli eventi di controllo
            //_client.


            Logger.Log(Logger.eLog.INFO, "FrnInstanceManager avviato");

            var pending = new List<UpdatedFile>();
            DateTime last = DateTime.UtcNow;

            try
            {
                while (await _ch.Reader.WaitToReadAsync(_cts.Token))
                {
                    pending.Clear();

                    // 1) prendo almeno un evento
                    pending.Add(await _ch.Reader.ReadAsync(_cts.Token));

                    // 2) finestra mobile: finché arrivano eventi prima che scada debounce, accumulo
                    while (true)
                    {
                        // svuoto tutto quello che c'è già
                        while (_ch.Reader.TryRead(out var msg))
                            pending.Add(msg);

                        // aspetto: o arriva un nuovo evento, o passa il tempo di quiete
                        var quietTask = Task.Delay(_opt.debounce_ms, _cts.Token);
                        var hasMoreTask = _ch.Reader.WaitToReadAsync(_cts.Token).AsTask();

                        var completed = await Task.WhenAny(quietTask, hasMoreTask);

                        if (completed == quietTask)
                        {
                            // nessun nuovo evento per debounce_ms => batch pronto
                            break;
                        }

                        // se haMoreTask ha completato, significa che c'è roba da leggere:
                        // il while ricomincia e "resetta" di fatto la finestra
                    }

                    Logger.Log(Logger.eLog.INFO, $"[BATCH] {pending.Count} eventi da eseguire");

                    foreach (var entry in pending)
                    {

                        var nodo = _instances.Where(n => n.Name == entry.Path).FirstOrDefault();
                        if (nodo != null)
                        {
                            nodo.Name = entry.NewInstanceName;
                            Logger.Log(Logger.eLog.DEBUG, $"Nome del nodo {nodo.Name} aggiornato");
                            entry.Processed = true;
                            continue;
                        }

                        nodo = _instances.Where(n => n.UrlFile == entry.Path).FirstOrDefault();
                        if (nodo != null)
                        {
                            var config = Utils.Common.GetNodeConfig(Path.Combine(_opt.path, "instances", entry.Path));
                            nodo.URL = config.Url;
                            nodo.Client = config.Client;
                            nodo.Camera = config.Camera;
                            Logger.Log(Logger.eLog.DEBUG, $"Configurazione del {nodo.Name} aggiornata");
                            entry.Processed = true;
                            continue;
                        }

                        nodo = _instances.Where(n => n.Files.Select(i => i.Path).Contains(entry.Path) || n.IsPathInNodeDomain(entry.Path)).FirstOrDefault();
                        if (nodo != null)
                        {
                            try
                            {

                                Logger.Log(Logger.eLog.INFO, $"File del nodo {nodo.Name} aggiornati");

                                // Aggiorno la lista dei file
                                //var nodePath = Path.Combine(_opt.path, "instances", nodo.Name);
                                //var nodeFiles = Directory.GetFiles(nodePath, "*.*", SearchOption.AllDirectories).Select(f => ParseNodeFileName(f)).Where(f => Path.GetFileName(f).ToLower() != "frn.yaml").ToList();
                                //nodo.Files = nodeFiles;

                                switch (entry.Info)
                                {
                                    case FileEntry.eFileChange.Added:

                                        Logger.Log(Logger.eLog.DEBUG, $"ADD {entry.Path}");
                                        nodo.Files.Add(new FileEntry
                                        {
                                            Path = entry.Path,
                                            Info = FileEntry.eFileChange.Added
                                        });
                                        break;

                                    case FileEntry.eFileChange.Modified:

                                        var fileToUpdate = nodo.Files.Where(f => f.Path == entry.Path).FirstOrDefault();
                                        if (fileToUpdate != null)
                                        {
                                            Logger.Log(Logger.eLog.DEBUG, $"CHG {entry.Path}");
                                            // aggiorno le proprietà del file
                                            fileToUpdate.Info = FileEntry.eFileChange.Modified;
                                        }
                                        else
                                        {

                                            // non dovrebbe mai succedere, ma in caso aggiungo il file

                                            Logger.Log(Logger.eLog.DEBUG, $"ADD {entry.Path}");
                                            nodo.Files.Add(new FileEntry
                                            {
                                                Path = entry.Path,
                                                Info = FileEntry.eFileChange.Added
                                            });
                                        }
                                        break;

                                    case FileEntry.eFileChange.Removed:

                                        var fileToRemove = nodo.Files.Where(f => f.Path == entry.Path).FirstOrDefault();
                                        if (fileToRemove != null)
                                        {
                                            Logger.Log(Logger.eLog.DEBUG, $"DEL {entry.Path}");
                                            nodo.Files.Remove(fileToRemove);
                                        }
                                        break;
                                }

                                entry.Processed = true;
                            }
                            catch { }
                        }

                    }

                    if (pending.Any(l => !l.Processed))
                    {
                        Logger.Log(Logger.eLog.WARNING, $"Eventi non associati a nessun nodo");
                        await CreateNodesList();
                    }

                    pending.Clear();

                    // scatenare eventuali azioni successive qui

                    foreach (var instance in _instances.Where(i => i.UpdateState != FrnInstance.eUpdateSate.NoChange).ToList())
                    {

                        var client = instance.Client;

                        var sendUpdate = false;
                        var delta = false;

                        if (instance.UpdateState.HasFlag(FrnInstance.eUpdateSate.Name))
                        {
                            Logger.Log(Logger.eLog.INFO, $"Il nome del nodo {instance.Name} è stato modificato, invio aggiornamento al server");
                            // invio aggiornamento al server
                            await CreateNodesList();
                            sendUpdate = true;
                            //await SendUpdateToClient(instance.Client, instance.Name);
                        }
                        else if (instance.UpdateState.HasFlag(FrnInstance.eUpdateSate.Client))
                        {
                            Logger.Log(Logger.eLog.INFO, $"Il Client del nodo {instance.Client} è stato modificato, invio aggiornamento al server");
                            // invio aggiornamento al server
                            sendUpdate = true;
                            //await SendUpdateToClient(instance.Client, instance.Name);
                        }
                        else if (instance.UpdateState.HasFlag(FrnInstance.eUpdateSate.Url))
                        {
                            Logger.Log(Logger.eLog.INFO, $"L'URL del nodo {instance.Name} è stato modificato, invio aggiornamento al server");
                            // invio aggiornamento al server
                            sendUpdate = true;
                            //await SendUpdateToClient(instance.Client, instance.Name);
                        }
                        else if (instance.UpdateState.HasFlag(FrnInstance.eUpdateSate.Files))
                        {
                            if (instance.Files.Where(f => f.Info == FileEntry.eFileChange.Added || f.Info == FileEntry.eFileChange.Modified).Count() == 0)
                                continue; // ignoro i files cancellati

                            Logger.Log(Logger.eLog.INFO, $"I file del nodo {instance.Name} sono stati modificati, invio aggiornamento al server");
                            // invio aggiornamento al server
                            sendUpdate = true;
                            delta = true;
                            //await SendUpdateToClient(instance.Client, instance.Name, true);
                        }
                        if (instance.UpdateState.HasFlag(FrnInstance.eUpdateSate.Camera))
                        {
                            Logger.Log(Logger.eLog.INFO, $"La camera del nodo {instance.Name}");

                            // azioni qui
                            sendUpdate = true;
                            delta = true;

                            //instance.UpdateState &= ~eUpdateSate.Camera;
                        }
                        if (sendUpdate)
                            await SendUpdateToClient(client, instance.Name, delta);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await _mqtt.Disconnect();
                Logger.Log(Logger.eLog.INFO, "Arresto FrnInstanceManager...");
            }
        }

        private FrnInstance[] GetInstances()
        {
            lock (_instancesLock)
                return _instances.ToArray();
        }

        private async Task PublishDiscovery()
        {
            await _discoveryLock.WaitAsync();
            try
            {
                string[] removedTopics;
                Abstract[] devices;
                lock (_instancesLock)
                {
                    devices = _instances.SelectMany(instance => instance.Devices).ToArray();
                    _removedDiscoveryTopics.ExceptWith(devices.Select(device => device.DiscoveryTopic));
                    removedTopics = _removedDiscoveryTopics.ToArray();
                }

                foreach (var topic in removedTopics)
                {
                    if (await _mqtt.RemoveDiscoveryConfig(topic))
                        lock (_instancesLock)
                            _removedDiscoveryTopics.Remove(topic);
                }

                foreach (var device in devices)
                    await _mqtt.PublishDiscoveryConfig(device);
            }
            finally
            {
                _discoveryLock.Release();
            }
        }

        private async Task OnClientConnectionStateChanged(string client, bool state)
        {
            var instances = GetInstances().Where(n => n.Client == client);
            foreach (var instance in instances)
            {
                var payload = (state) ? "online" : "offline";
                Logger.Log(Logger.eLog.INFO, $"Stato avaiability '{client}' cambiato: {payload}");
                await _mqtt.PublishDeviceAvailability(instance.Devices.FirstOrDefault(d => d is State), payload);
            }
        }

        void Enqueue(string kind, string fullPath, string oldName = null)
        {

            if (kind == "CHANGED" && Directory.Exists(fullPath))
            {
                // ignoro le modifiche alle cartelle
                return;
            }

            var path = fullPath.Replace(Path.Combine(_opt.path, "instances"), "");
            if (path == "")
            {
                // ignoro path radice
                return;
            }
            path = path.Substring(1);
            bool isInstanceName = false;

            if (Directory.Exists(fullPath))
            {
                if (path.Split(Path.DirectorySeparatorChar).Count() == 1)
                    isInstanceName = true;
                else
                    // non è la cartella che identifica il nome dell'istanza, quindi ignoro
                    return;
            }

            Logger.Log(Logger.eLog.DEBUG, $"Enqueue: {kind} - {path}");

            if (oldName != null)
            {
                oldName = oldName.Replace(Path.Combine("instances"), "");
                if (oldName != "")
                    oldName = oldName.Substring(1);
            }

            switch (kind)
            {
                case "CREATED":
                    _ch.Writer.TryWrite(new UpdatedFile
                    {
                        Path = path,
                        Info = FileEntry.eFileChange.Added
                    });
                    break;

                case "CHANGED":
                    _ch.Writer.TryWrite(new UpdatedFile
                    {
                        Path = path,
                        Info = FileEntry.eFileChange.Modified
                    });
                    break;

                case "DELETED":
                    _ch.Writer.TryWrite(new UpdatedFile
                    {
                        Path = path,
                        Info = FileEntry.eFileChange.Removed
                    });
                    break;

                case "RENAMED":

                    if (isInstanceName)
                    {
                        _ch.Writer.TryWrite(new UpdatedFile
                        {
                            Path = oldName,
                            NewInstanceName = path,
                            Info = FileEntry.eFileChange.Modified
                        });
                    }
                    else
                    {
                        _ch.Writer.TryWrite(new UpdatedFile
                        {
                            Path = oldName,
                            Info = FileEntry.eFileChange.Removed
                        });
                        _ch.Writer.TryWrite(new UpdatedFile
                        {
                            Path = path,
                            Info = FileEntry.eFileChange.Added
                        });
                    }
                    break;
            }
        }

        async Task CreateNodesList()
        {

            var nodes = Directory.GetDirectories(Path.Combine(_opt.path, "instances"));

            if (nodes.Length == 0)
                Logger.Log(Logger.eLog.INFO, "Creazione struttura dei nodi");
            else
                Logger.Log(Logger.eLog.INFO, "Aggiornamento struttura dei nodi");

            // rimuovo eventuali nodi cancellati
            var nodesToRemove = GetInstances().Where(n => !nodes.Contains(Path.Combine(_opt.path, "instances", n.Name))).ToList();
            foreach (var node in nodesToRemove)
            {
                Logger.Log(Logger.eLog.DEBUG, $"Rimozione nodo: {node.Name}");
                lock (_instancesLock)
                {
                    _instances.Remove(node);
                    _removedDiscoveryTopics.UnionWith(node.Devices.Select(device => device.DiscoveryTopic));
                }
            }

            foreach (var nodePath in nodes)
            {
                var nodeName = Path.GetFileName(nodePath);
                Logger.Log(Logger.eLog.DEBUG, $"Inizializzazione nodo: {nodeName}");

                if (!File.Exists(Path.Combine(nodePath, "frn.yaml")))
                {
                    Logger.Log(Logger.eLog.ERROR, $"URL AlterFRN non specificato per il nodo: {nodeName}");
                    continue;
                }

                var urlFile = Path.Combine(nodePath, "frn.yaml");
                var config = Utils.Common.GetNodeConfig(urlFile);
                var nodeFiles = Directory.GetFiles(nodePath, "*.*", SearchOption.AllDirectories).Select(f => ParseNodeFileName(f)).Where(f => Path.GetFileName(f).ToLower() != "frn.yaml").ToList();

                var node = _instances.Where(n => n.Name == nodeName).FirstOrDefault();
                if (node != null)
                {
                    // nodo esistente

                    Logger.Log(Logger.eLog.DEBUG, $"Nodo {nodeName} già esistente, lo aggiorno");
                    node.Client = config.Client;
                    node.URL = config.Url;
                    node.Camera = config.Camera;
                    //node.Files = nodeFiles;
                    if (node.UpdateState.HasFlag(FrnInstance.eUpdateSate.Url))
                    {
                        // scarico AlterFRN aggiornato
                        GetAlterFRN(config.Url, false);
                    }
                }
                else
                {
                    // nuovo nodo

                    GetAlterFRN(config.Url, false);

                    var files = new List<FileEntry>();
                    foreach (var f in nodeFiles)
                        files.Add(new FileEntry { Path = f });

                    node = new FrnInstance(nodeName, config.Client, config.Url, config.Camera, ParseNodeFileName(urlFile), files);

                    node.Devices.Add(new Switch(nodeName, SensorNames.SwitchFRN.Name, SensorNames.SwitchFRN.Type));
                    node.Devices.Add(new Switch(nodeName, SensorNames.SwitchLOG.Name, SensorNames.SwitchLOG.Type));
                    node.Devices.Add(new Switch(nodeName, SensorNames.SwitchPTT.Name, SensorNames.SwitchPTT.Type));
                    node.Devices.Add(new Switch(nodeName, SensorNames.SwitchWatchdog.Name, SensorNames.SwitchWatchdog.Type));
                    node.Devices.Add(new State(nodeName, SensorNames.StateFRN));
                    node.Devices.Add(new Log(nodeName, SensorNames.Log));
                    node.Devices.Add(new PhotoCommand(nodeName, SensorNames.PhotoCommand));
                    node.Devices.Add(new PhotoResult(nodeName, SensorNames.PhotoResult));
                    node.Devices.Add(new Camera(nodeName, SensorNames.Camera));
                    node.Devices.Add(new Button(nodeName, SensorNames.ButtonReboot.Name, SensorNames.ButtonReboot.Type));

                    lock (_instancesLock)
                        _instances.Add(node);
                }
            }

            if (_mqtt.IsConnected)
                await PublishDiscovery();
        }

        string ParseNodeFileName(string file)
        {
            var tmp = file.Replace(Path.Combine(_opt.path, "instances"), "");
            if (tmp != null)
                tmp = tmp.Substring(1);
            return tmp;
        }

        byte[] GetAlterFRN(string Url, bool ReturnData = true)
        {
            var cacheFile = Path.Combine(_cachePath, Path.GetFileNameWithoutExtension(Url) + ".lzma");
            if (File.Exists(cacheFile))
            {
                Logger.Log(Logger.eLog.DEBUG, $"Recupero AlterFRN da cache: {cacheFile}");
                return (ReturnData) ? File.ReadAllBytes(cacheFile) : null;
            }
            using (var client = new HttpClient())
            {
                try
                {
                    Logger.Log(Logger.eLog.DEBUG, $"AlterFRN non presente in cache, lo scarico: {cacheFile}");
                    var data = Utils.Common.ConvertTgzToZip(client.GetByteArrayAsync(Url).Result, System.IO.Compression.CompressionLevel.NoCompression);

                    Logger.Log(Logger.eLog.DEBUG, $"Compressione in LZMA: {cacheFile}");
                    string msg = "";
                    data = LZMA.Encode(data, out msg);
                    if (data == null)
                    {
                        Logger.Log(Logger.eLog.ERROR, $"Errore durante la compressione LZMA di AlterFRN: {msg}");
                        return null;
                    }

                    // scrivo in cache
                    File.WriteAllBytes(cacheFile, data);

                    return (ReturnData) ? data : null;
                }
                catch (Exception ex)
                {
                    Logger.Log(Logger.eLog.ERROR, $"Errore durante il download di AlterFRN da {Url}: {ex.Message}");
                    return null;
                }
            }
        }

        async Task SendUpdateToClient(string Client, string InstanceName = null, bool delta = false)
        {

            if (!_mqtt.GetOnlineClients().Contains(Client))
            {
                Logger.Log(Logger.eLog.INFO, $"Il client {Client} per il nodo {InstanceName} non risulta online, impossibile inviare l'aggiornamento");
                return;
            }

            var instances = GetInstances().Where(n => n.Client == Client && (InstanceName == null || n.Name == InstanceName));

            if (instances.Count() == 0)
            {
                var msg = $"Nessuna istanza associata al client {Client}";
                Logger.Log(Logger.eLog.WARNING, msg);
                await _mqtt.PublishControlCommand(new Messages.Control.ClientNotify()
                {
                    Client = Client,
                    Success = false,
                    Message = msg
                });
                return;
            }

            var notify = new Messages.Control.ClientNotify()
            {
                Client = Client,
                Success = true,
                Message = "Invio aggiornamento al client"
            };

            foreach (var instance in instances)
            {
                notify.FrnDataList.Add(new Messages.Control.FrnData()
                {
                    Name = instance.Name,
                    Camera = instance.Camera,
                    // invio AlterFRN compresso in LZMA
                    Frn = (delta) ? null : new Messages.Control.FrnFiles()
                    {
                        Data = GetAlterFRN(instance.URL),
                        CompressionMode = Messages.Control.FrnFiles.eCompressionMode.LZMA
                    },
                    // invio configurazione di istanza
                    Config = (delta) ?
                        // vengono inviati i soli files modificati
                        await Messages.Control.FrnFiles.Create(Path.Combine(_opt.path, "instances"), instance.Files
                        .Where(i => i.Info == FileEntry.eFileChange.Added || i.Info == FileEntry.eFileChange.Modified)
                        .Select(i => i.Path).ToArray(), Messages.Control.FrnFiles.eCompressionMode.LZMA) :
                        // viene inviato tutto
                        await Messages.Control.FrnFiles.Create(Path.Combine(_opt.path, "instances"), instance.Files
                        .Select(i => i.Path).ToArray(), Messages.Control.FrnFiles.eCompressionMode.DEFLATE)

                });

                // azzero lo stato di aggiornamento dei file
                instance.ClearState();
                foreach (var file in instance.Files)
                    file.Info = FileEntry.eFileChange.NoChange;
            }

            // invia il comando
            await _mqtt.PublishControlCommand(notify);
        }
    }
}
