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
            _mqtt.OnClientConnected += client => _ch.Writer.TryWrite(new UpdatedFile { ClientRequest = client });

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

            using var watcher = new FileSystemWatcher(Path.Combine(_opt.path, "instances"))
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

                _ch.Writer.TryWrite(new UpdatedFile { Path = "" });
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

                    var clientRequests = pending.Where(entry => entry.ClientRequest != null)
                        .Select(entry => entry.ClientRequest).ToHashSet();
                    pending.RemoveAll(entry => entry.ClientRequest != null);

                    if (pending.Any(entry => string.IsNullOrEmpty(Path.GetDirectoryName(entry.Path)) || IsRootInstanceFile(entry.Path, "frn.yaml") ||
                        (entry.Info == FileEntry.eFileChange.Removed && IsRootInstanceFile(entry.Path, FrnClientFiles.NetConfig) &&
                         _instances.Any(node => node.Kind == FrnClientKind.FrnNet && node.IsPathInNodeDomain(entry.Path)))))
                        await CreateNodesList();

                    foreach (var entry in pending)
                    {
                        if (string.IsNullOrEmpty(Path.GetDirectoryName(entry.Path)) || IsRootInstanceFile(entry.Path, "frn.yaml"))
                        {
                            entry.Processed = true;
                            continue;
                        }

                        var nodo = _instances.FirstOrDefault(n => n.IsPathInNodeDomain(entry.Path));
                        if (nodo != null)
                        {
                            if (!IsManagedFile(nodo.Kind, entry.Path))
                            {
                                entry.Processed = true;
                                continue;
                            }

                            try
                            {

                                Logger.Log(Logger.eLog.INFO, $"File del nodo {nodo.Name} aggiornati");

                                // Aggiorno la lista dei file
                                //var nodePath = Path.Combine(_opt.path, "instances", nodo.Name);
                                //var nodeFiles = Directory.GetFiles(nodePath, "*.*", SearchOption.AllDirectories).Select(f => ParseNodeFileName(f)).Where(f => Path.GetFileName(f).ToLower() != "frn.yaml").ToList();
                                //nodo.Files = nodeFiles;

                                switch (entry.Info)
                                {
                                    case FileEntry.eFileChange.Added when !nodo.Files.Any(f => f.Path == entry.Path):

                                        Logger.Log(Logger.eLog.DEBUG, $"ADD {entry.Path}");
                                        nodo.Files.Add(new FileEntry
                                        {
                                            Path = entry.Path,
                                            Info = FileEntry.eFileChange.Added
                                        });
                                        break;

                                    case FileEntry.eFileChange.Added:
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

                    foreach (var client in clientRequests)
                        await SendUpdateToClient(client);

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
                            Logger.Log(Logger.eLog.INFO, $"Pacchetto del nodo {instance.Name} da aggiornare (client, URL o impostazione TLS).");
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
                            delta = !sendUpdate || delta;
                            sendUpdate = true;

                            //instance.UpdateState &= ~eUpdateSate.Camera;
                        }
                        if (sendUpdate && !clientRequests.Contains(client))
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

            var path = ParseNodeFileName(fullPath);
            if (path == ".")
            {
                // ignoro path radice
                return;
            }
            var fileName = Path.GetFileName(path);
            if (kind == "CHANGED" && !IsRootInstanceFile(path, "frn.yaml") &&
                !FrnClientFiles.IsAlterConfig(fileName) && !FrnClientFiles.IsNetConfig(fileName) &&
                !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(_opt.filter, Path.GetFileName(path), ignoreCase: true))
                return;
            if (Directory.Exists(fullPath) && !string.IsNullOrEmpty(Path.GetDirectoryName(path)))
                return;

            Logger.Log(Logger.eLog.DEBUG, $"Enqueue: {kind} - {path}");

            if (oldName != null)
                oldName = ParseNodeFileName(oldName);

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

                var urlFile = Path.Combine(nodePath, "frn.yaml");
                var node = _instances.Where(n => n.Name == nodeName).FirstOrDefault();
                var config = File.Exists(urlFile) ? Utils.Common.GetNodeConfig(urlFile) : null;
                (FrnClientKind Kind, string Url, bool InsecureTls) package;
                try
                {
                    package = (config ?? throw new FormatException("frn.yaml assente o non valido.")).GetActivePackage();
                }
                catch (FormatException ex)
                {
                    Logger.Log(Logger.eLog.ERROR, $"Istanza '{nodeName}' ignorata: {ex.Message}");
                    if (node != null)
                        lock (_instancesLock)
                        {
                            _instances.Remove(node);
                            _removedDiscoveryTopics.UnionWith(node.Devices.Select(device => device.DiscoveryTopic));
                        }
                    continue;
                }

                var nodeFiles = Directory.GetFiles(nodePath, "*", SearchOption.AllDirectories)
                    .Select(ParseNodeFileName).Where(f => IsManagedFile(package.Kind, f)).ToList();
                if (package.Kind == FrnClientKind.FrnNet && !File.Exists(Path.Combine(nodePath, FrnClientFiles.NetConfig)))
                {
                    Logger.Log(Logger.eLog.ERROR, $"Istanza '{nodeName}' ignorata: manca {FrnClientFiles.NetConfig}.");
                    if (node != null)
                        lock (_instancesLock)
                        {
                            _instances.Remove(node);
                            _removedDiscoveryTopics.UnionWith(node.Devices.Select(device => device.DiscoveryTopic));
                        }
                    continue;
                }
                if (node != null)
                {
                    // nodo esistente

                    Logger.Log(Logger.eLog.DEBUG, $"Nodo {nodeName} già esistente, lo aggiorno");
                    node.Client = config.Client;
                    var changedPackage = node.Kind != package.Kind || node.URL != package.Url;
                    node.Kind = package.Kind;
                    node.URL = package.Url;
                    node.InsecureTls = package.InsecureTls;
                    node.Camera = config.Camera;
                    if (changedPackage)
                        node.Files = new ItemSyncObservableCollection<FileEntry>(nodeFiles.Select(f => new FileEntry { Path = f }).ToList());
                }
                else
                {
                    // nuovo nodo

                    var files = new List<FileEntry>();
                    foreach (var f in nodeFiles)
                        files.Add(new FileEntry { Path = f });

                    node = new FrnInstance(nodeName, config.Client, package.Url, package.Kind, package.InsecureTls, config.Camera, ParseNodeFileName(urlFile), files);
                    node.UpdateState = FrnInstance.eUpdateSate.Url;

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

        string ParseNodeFileName(string file) => Path.GetRelativePath(Path.Combine(_opt.path, "instances"), file);

        private static bool IsRootInstanceFile(string path, string name) => path != null &&
            string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(path) is { Length: > 0 } directory &&
            string.IsNullOrEmpty(Path.GetDirectoryName(directory));

        private static bool IsManagedFile(FrnClientKind kind, string path)
        {
            var name = Path.GetFileName(path);
            return !IsRootInstanceFile(path, "frn.yaml") &&
                (!FrnClientFiles.IsAlterConfig(name) || kind == FrnClientKind.AlterFrn) &&
                (!FrnClientFiles.IsNetConfig(name) || kind == FrnClientKind.FrnNet);
        }

        private static readonly HttpClient PackageHttpClient = new();
        private static readonly HttpClient InsecurePackageHttpClient = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        });
        private readonly SemaphoreSlim _packageCacheLock = new(1, 1);

        async Task<byte[]> GetPackage(FrnClientKind kind, string url, bool insecureTls)
        {
            var cacheDirectory = Path.Combine(_cachePath, kind == FrnClientKind.FrnNet ? "frnnet" : "alterfrn");
            if (insecureTls)
                cacheDirectory = Path.Combine(cacheDirectory, "insecure-tls");
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)));
            var cacheFile = Path.Combine(cacheDirectory, key + ".lzma");
            await _packageCacheLock.WaitAsync(_cts.Token);
            try
            {
                if (File.Exists(cacheFile))
                    return await File.ReadAllBytesAsync(cacheFile, _cts.Token);

                // La cache AlterFRN preesistente resta utilizzabile durante la migrazione.
                var legacyName = Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);
                var legacyFile = Path.Combine(_cachePath, legacyName + ".lzma");
                if (!insecureTls && kind == FrnClientKind.AlterFrn && !string.IsNullOrEmpty(legacyName) && File.Exists(legacyFile))
                    return await File.ReadAllBytesAsync(legacyFile, _cts.Token);

                Logger.Log(Logger.eLog.INFO, $"Download pacchetto {kind} non presente in cache ({legacyName}).");
                if (insecureTls)
                    Logger.Log(Logger.eLog.WARNING, $"Verifica del certificato TLS disattivata per il download {kind} da '{new Uri(url).IdnHost}'.");
                var httpClient = insecureTls ? InsecurePackageHttpClient : PackageHttpClient;
                var data = await httpClient.GetByteArrayAsync(url, _cts.Token);
                if (kind == FrnClientKind.AlterFrn)
                    data = Utils.Common.ConvertTgzToZip(data, System.IO.Compression.CompressionLevel.NoCompression);
                var compressed = LZMA.Encode(data, out var error);
                if (compressed == null)
                    throw new InvalidDataException($"Compressione LZMA non riuscita: {error}");

                Directory.CreateDirectory(cacheDirectory);
                await File.WriteAllBytesAsync(cacheFile, compressed, _cts.Token);
                return compressed;
            }
            finally
            {
                _packageCacheLock.Release();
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
                if (instance.Kind == FrnClientKind.FrnNet && !_mqtt.SupportsFrnNet(Client))
                {
                    Logger.Log(Logger.eLog.WARNING, $"Aggiornare il client FrnRA '{Client}' prima di distribuire FrnNet per '{instance.Name}'.");
                    continue;
                }

                byte[] package = null;
                if (!delta)
                {
                    try
                    {
                        package = await GetPackage(instance.Kind, instance.URL, instance.InsecureTls);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException || ex is OperationCanceledException && !_cts.IsCancellationRequested)
                    {
                        Logger.Log(Logger.eLog.ERROR, $"Pacchetto {instance.Kind} non disponibile per '{instance.Name}'.", ex);
                        continue;
                    }
                }

                var files = instance.Files.Where(i => !delta || i.Info is FileEntry.eFileChange.Added or FileEntry.eFileChange.Modified)
                    .Select(i => i.Path).ToArray();
                var config = files.Length == 0 ? null : await Messages.Control.FrnFiles.Create(Path.Combine(_opt.path, "instances"), files,
                    delta ? Messages.Control.FrnFiles.eCompressionMode.LZMA : Messages.Control.FrnFiles.eCompressionMode.DEFLATE);
                if (files.Length != 0 && config == null)
                    continue;

                notify.FrnDataList.Add(new Messages.Control.FrnData()
                {
                    Name = instance.Name,
                    Kind = instance.Kind,
                    Camera = instance.Camera,
                    Frn = (delta) ? null : new Messages.Control.FrnFiles()
                    {
                        Data = package,
                        CompressionMode = Messages.Control.FrnFiles.eCompressionMode.LZMA
                    },
                    Config = config

                });
            }

            // Il filesystem può cambiare durante il download o la compressione.
            var ready = instances.ToDictionary(instance => instance.Name);
            notify.FrnDataList.RemoveAll(data => !IsPackageStillActive(ready[data.Name]));
            if (notify.FrnDataList.Count == 0)
                return;
            await _mqtt.PublishControlCommand(notify);

            foreach (var data in notify.FrnDataList)
            {
                var instance = ready[data.Name];
                instance.ClearState();
                foreach (var file in instance.Files)
                    file.Info = FileEntry.eFileChange.NoChange;
            }

        }

        private bool IsPackageStillActive(FrnInstance instance)
        {
            var path = Path.Combine(_opt.path, "instances", instance.Name);
            var config = Utils.Common.GetNodeConfig(Path.Combine(path, "frn.yaml"));
            try
            {
                if (config != null && (string.IsNullOrEmpty(config.Client) ? instance.Name : config.Client) == instance.Client &&
                    config.GetActivePackage() == (instance.Kind, instance.URL, instance.InsecureTls) &&
                    (instance.Kind != FrnClientKind.FrnNet || File.Exists(Path.Combine(path, FrnClientFiles.NetConfig))))
                    return true;
            }
            catch (FormatException ex)
            {
                Logger.Log(Logger.eLog.WARNING, $"Configurazione non valida per '{instance.Name}': {ex.Message}");
            }
            Logger.Log(Logger.eLog.INFO, $"Configurazione di '{instance.Name}' cambiata: aggiornamento non inviato.");
            return false;
        }
    }
}
