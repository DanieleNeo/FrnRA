//#define TEST

using FrnRA.Common;
using FrnRA.Messages;
using FrnRA.Messages.Control;
using FrnRA.Utils;
using System.Device.Gpio;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using static FrnRA.Comunication.Client;

namespace FrnRA.Client
{

    static class LibC
    {
        [DllImport("libc", SetLastError = true)]
        public static extern int kill(int pid, int sig);
        public const int SIGTERM = 15;
        public const int SIGKILL = 9;
    }

    internal class Main
    {
        FrnRA.Comunication.Client _mqtt;
        ClientConfig _ClientConfig;
        protected CancellationTokenSource _cts;
        private TaskCompletionSource<bool> _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly HashSet<string> _initializedInstances = new();
        private int _restartInProgress;
        private bool RestartInProgress => Volatile.Read(ref _restartInProgress) != 0;

        public Main(FrnRA.Comunication.Client mqtt, ClientConfig clientConfig, CancellationTokenSource cts)
        {
            _mqtt = mqtt;
            _ClientConfig = clientConfig;
            _cts = cts;
        }

        public async Task SendStartedState(bool state) => await _mqtt.PublishAvailabilityStartedState(state);

        public async Task Start()
        {
            /*
             * EVENTI 
             */

            _mqtt.OnControlNotifyReceived += async (msg) =>
            {
                if (RestartInProgress)
                    return;

                if (!msg.Success)
                {
                    Logger.Log(Logger.eLog.ERROR, $"Notifica di errore dal server: {msg.Message}");
                    return;
                }

                Logger.Log(Logger.eLog.INFO, $"Notifica dal server: {msg.Message}");
                // accoda gli eventi operativi per processarli in un secondo momento
                _mqtt.Gate.SetNonOperational();

                try
                {
                    var anySucceeded = false;
                    foreach (var instance in msg.FrnDataList)
                    {
                        var registered = _mqtt.Instances[instance.Name];
                        try
                        {
                            var destination = Path.Combine(Path.GetTempPath(), instance.Name);
                            if (!Enum.IsDefined(instance.Kind) || (registered.Kind != instance.Kind && instance.Frn == null))
                                throw new InvalidDataException($"Aggiornamento senza pacchetto valido per '{instance.Name}'.");
                            var updateFrn = instance.Frn != null || instance.Config != null;
                            var isFrnRunning = registered.Runtime.Proc is { HasExited: false };
                            var cmdFrn = (Messages.Switch)registered.GetCommandFromDesc(SensorNames.SwitchFRN.Name);
                            var status = registered.GetStateFromDesc(SensorNames.StateFRN);

                            // aggiornamento
                            status.payload = "In aggiornamento...";
                            await _mqtt.PublishCommandState(status);

                            if (updateFrn && isFrnRunning)
                            {
                                Logger.Log(Logger.eLog.INFO, $"Istanza '{instance.Name}' in esecuzione, arresto prima di aggiornare i file");
                                if (!await StopFrnProcess(cmdFrn))
                                    throw new InvalidOperationException($"Impossibile arrestare '{instance.Name}' prima dell'aggiornamento.");
                            }

                            // durante l'aggiornamento disattiva tutti i sensori di istanza
                            if (updateFrn)
                                await _mqtt.PublishDeviceAvailability(cmdFrn, "offline");

                            /* Aggiorna i file FRN sul filesystem */
                            if (instance.Frn != null)
                            {
                                Logger.Log(Logger.eLog.INFO, $"Installazione {instance.Kind} per '{instance.Name}'");
                                if (instance.Kind == FrnClientKind.FrnNet)
                                    await FrnNetPackage.InstallAsync(instance.Frn.Data, destination, _cts.Token);
                                else
                                    await instance.Frn.Save(destination, instance.Kind);
                            }
                            if (instance.Config != null)
                            {
                                Logger.Log(Logger.eLog.INFO, $"Salvataggio FRN Config '{instance.Name}'");
                                var ptt = await instance.Config.Save(Path.GetTempPath(), instance.Kind);
                                if (!string.IsNullOrEmpty(ptt))
                                    registered.PttConfig = ptt;
                            }
                            if (updateFrn && instance.Kind == FrnClientKind.FrnNet)
                            {
                                var config = Path.Combine(destination, FrnClientFiles.NetConfig);
                                if (!File.Exists(config))
                                    throw new FileNotFoundException("Configurazione FrnNet obbligatoria non trovata.", config);
                                registered.PttConfig = null;
                            }
                            registered.Kind = instance.Kind;
                            registered.CameraConfig = instance.Camera;
                            /* fine */

                            // riattiva i sensori di istanza
                            if (updateFrn)
                                await _mqtt.PublishDeviceAvailability(cmdFrn, "online");

                            status.payload = "Pronto";
                            await _mqtt.PublishCommandState(status);

                            if (updateFrn && isFrnRunning)
                            {
                                Logger.Log(Logger.eLog.INFO, $"Riattivo '{instance.Name}' in esecuzione prima dell'aggiornamento");
                                cmdFrn.payload = "ON";
                                await StartFrnProcess(cmdFrn);
                            }

                            if (_initializedInstances.Add(instance.Name))
                            {
                                foreach (var device in registered.Devices.OfType<IState>())
                                    if (string.IsNullOrEmpty(device.payload))
                                    {
                                        device.payload = device.DefaultPayload;
                                        await _mqtt.PublishCommandState(device);
                                    }

                                // inoltre imposto avalaibility dei singoli sensori
                                foreach (var device in registered.Devices)
                                    if (device is PhotoCommand || device is PhotoResult || device is Camera)
                                        await _mqtt.PublishDeviceAvailability(device, instance.Camera?.Enabled == true ? "online" : "offline", Comunication.Base.eAvailabilityType.SingleSensor);
                                    else
                                        await _mqtt.PublishDeviceAvailability(device, "online", Comunication.Base.eAvailabilityType.SingleSensor);

                            }
                            await _mqtt.PublishDeviceAvailability(registered.GetCommandFromDesc(SensorNames.SwitchPTT.Name),
                                registered.Kind == FrnClientKind.AlterFrn && registered.Runtime.Proc is not { HasExited: false } ? "online" : "offline",
                                Comunication.Base.eAvailabilityType.SingleSensor);
                            anySucceeded = true;
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            Logger.Log(Logger.eLog.ERROR, $"Aggiornamento FRN non completato per '{instance.Name}'.", ex);
                            var failedState = registered.GetStateFromDesc(SensorNames.StateFRN);
                            failedState.payload = "Errore aggiornamento";
                            await _mqtt.PublishCommandState(failedState);
                        }
                    }

                    if (anySucceeded && !_firstStarted.Task.IsCompleted)
                    {
                        await SendStartedState(true);
                        _firstStarted.TrySetResult(true);
                    }
                }
                finally
                {
                    _mqtt.Gate.SetOperational();
                }

            };

            _mqtt.OnCommandReceived += async (cmd) =>
            {
                if (RestartInProgress)
                    return;

                switch (cmd)
                {
                    case Messages.Switch switchCommand:

                        switch (switchCommand.desc)
                        {
                            case string s when s == SensorNames.SwitchFRN.Name:
                                Logger.Log(Logger.eLog.DEBUG, $"Ricevuto comando FRN: Azione='{switchCommand.payload}'");
                                if (switchCommand.payload == "ON")
                                    await StartFrnProcess(switchCommand);
                                else
                                    await StopFrnProcess(switchCommand);
                                break;

                            case string s when s == SensorNames.SwitchLOG.Name:
                                Logger.Log(Logger.eLog.DEBUG, $"Ricevuto comando LOG: Azione='{switchCommand.payload}'");
                                await _mqtt.PublishCommandState(switchCommand);
                                break;

                            case string s when s == SensorNames.SwitchPTT.Name:
                                Logger.Log(Logger.eLog.DEBUG, $"Ricevuto comando PTT: Azione='{switchCommand.payload}'");
                                await TestPTT(switchCommand);
                                break;

                            case string s when s == SensorNames.SwitchWatchdog.Name:
                                Logger.Log(Logger.eLog.DEBUG, $"Ricevuto comando Watchdog: Azione='{switchCommand.payload}'");

                                var instance = _mqtt.Instances[cmd.BaseName];
                                instance.Runtime.WatchdogEnabled = (switchCommand.payload == "ON");

                                await _mqtt.PublishCommandState(switchCommand);
                                break;

                        }

                        break;

                    case Messages.PhotoCommand photoCommand:
                        await SnapPhoto(photoCommand);
                        break;

                    case Messages.Button button:
                        switch (button.desc)
                        {
                            case string s when s == SensorNames.ButtonReboot.Name:
                                await RestartClientAsync();
                                break;
                        }
                        break;

                }
            };

            await _mqtt.ConnectAsync(TimeSpan.FromMinutes(5));
            if (!_mqtt.IsConnected)
            {
                Logger.Log(Logger.eLog.FATAL, "Impossibile connettersi al broker MQTT, uscita in corso...");
                _cts.Cancel();
                return;
            }

            while (!_firstStarted.Task.IsCompleted && !_cts.IsCancellationRequested)
            {
                Logger.Log(Logger.eLog.DEBUG, "In attesa di notifiche di avvio dal server...");
                await _mqtt.PublishControlCommand(new ClientStart
                {
                    ClientName = _ClientConfig.Client
                });
                try
                {
                    await _firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), _cts.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // riprova
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            Logger.Log(Logger.eLog.INFO, "Client avviato");

        }

        private async Task RestartClientAsync()
        {
            if (Interlocked.CompareExchange(ref _restartInProgress, 1, 0) != 0)
                return;

            Logger.Log(Logger.eLog.INFO, "Ricevuto comando Reboot: arresto delle sessioni FRN gestite.");
            var allStopped = false;
            try
            {
                var stops = _mqtt.Instances.Values.Select(instance => StopFrnProcess(
                    (Messages.Switch)instance.GetCommandFromDesc(SensorNames.SwitchFRN.Name), onlyRunning: true));
                allStopped = (await Task.WhenAll(stops)).All(stopped => stopped);
                if (!allStopped)
                {
                    Logger.Log(Logger.eLog.ERROR, "Riavvio annullato: non tutte le sessioni FRN sono state arrestate.");
                    return;
                }

                Logger.Log(Logger.eLog.INFO, "Sessioni FRN arrestate, chiusura del client.");
                _cts.Cancel();
            }
            finally
            {
                if (!allStopped)
                    Volatile.Write(ref _restartInProgress, 0);
            }
        }

        #region START / STOP PROCESSO FRN

        private async Task<bool> RunShellScriptAsync(
            SlidingLogWindow logWindow,
            string scriptPath,
            string arguments = "",
            CancellationToken ct = default)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "/bin/bash",              // oppure /bin/sh
                    Arguments = $"{scriptPath} {arguments}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                using var process = new Process { StartInfo = psi };

                process.Start();

                // Leggi output in parallelo (evita deadlock)
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();

                await process.WaitForExitAsync(ct);

                var stdout = await stdoutTask;
                var stderr = await stderrTask;

                if (process.ExitCode == 0)
                {
                    logWindow.AddLine("SCRIPT OUTPUT|" + stdout);
                }
                else
                {
                    var output = stdout + Environment.NewLine + stderr;
                    logWindow.AddLine("SCRIPT OUTPUT|" + output);
                }

                Logger.Log(Logger.eLog.INFO, $"Script eseguito, return code {process.ExitCode}");

                return process.ExitCode == 0;
            }
            catch (Exception ex)
            {
                Logger.Log(Logger.eLog.ERROR, $"Errore durante l'esecuzione dello script '{scriptPath}'", ex);
            }
            return false;
        }

        static void SafeFireAndForget(Task t)
        {
            _ = t.ContinueWith(
                x => Logger.Log(Logger.eLog.ERROR, "Task faulted: {0}", x.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        async Task StartFrnProcess(Messages.Switch command, bool startedByWatchdog = false)
        {
            var instance = _mqtt.Instances[command.BaseName];

            var logcmd = instance.GetCommandFromDesc(SensorNames.SwitchLOG.Name);
            var pttcmd = instance.GetCommandFromDesc(SensorNames.SwitchPTT.Name);
            var status = instance.GetStateFromDesc(SensorNames.StateFRN);
            var log = instance.GetStateFromDesc(SensorNames.Log);

            var rt = instance.Runtime;

            await rt.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (RestartInProgress)
                    return;

                if (rt.Proc != null && !rt.Proc.HasExited)
                {
                    Logger.Log(Logger.eLog.WARNING, "Tentativo di avvio di processo {0} già avviato", instance.Name);
                    status.payload = "Running";
                    await _mqtt.PublishCommandState(status).ConfigureAwait(false);
                    await _mqtt.PublishCommandState(command).ConfigureAwait(false);
                    return;
                }

                Logger.Log(Logger.eLog.INFO, "Avvio processo FRN {0}", instance.Name);

                // il file non dovrebbe esistere, ma lo rimuovo in ogni caso PER SICUREZZA
                var pidFile = "/tmp/" + instance.Name + "/frnclient.pid";
                try { if (File.Exists(pidFile)) File.Delete(pidFile); } catch { }

                if (!startedByWatchdog)
                    await ResetWatchdog(instance.Name).ConfigureAwait(false);

                // Disattivo PTT
                await _mqtt.PublishDeviceAvailability(pttcmd, "offline", Comunication.Base.eAvailabilityType.SingleSensor).ConfigureAwait(false);

                // Reset stato stop + “start time” (serve al watchdog)
                rt.Stopping = false;

                // Cleanup eventuale residuo
                try { rt.Proc?.Dispose(); } catch { }
                rt.Proc = null;

                // Setup log buffering
                var window = new SlidingLogWindow(maxLines: 200);

                // Nuova CTS log
                rt.LogCts?.Cancel();
                try { rt.LogCts?.Dispose(); } catch { }
                rt.LogCts = new CancellationTokenSource();

                // Tail publisher (salvo task per stop ordinato)
                rt.TailTask = RunTailPublisherAsync(
                    window,
                    publishMqttAsync: _mqtt.PublishCommandState,
                    logcmd: logcmd,
                    state: log,
                    interval: TimeSpan.FromMilliseconds(250),
                    ct: rt.LogCts.Token);

                // se esiste un file "audioinit.sh" , eseguilo prima di avviare il processo (serve per inizializzare l'audio su Raspberry)
                var script = "/tmp/" + instance.Name + "/audioinit.sh";
                if (File.Exists(script))
                {
                    await RunShellScriptAsync(window, script);
                }

                var destination = Path.Combine(Path.GetTempPath(), instance.Name);
                var process = new Process();
                process.StartInfo = new ProcessStartInfo
                {
#if TEST
                    FileName = "/tmp/" + instance.Name + "/test.exe",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
#else
                    FileName = Path.Combine(destination, instance.Kind == FrnClientKind.FrnNet ? "frn.sh" : FrnClientFiles.AlterExecutable),
                    WorkingDirectory = destination,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
#endif
                };
#if !TEST
                if (instance.Kind == FrnClientKind.FrnNet)
                {
                    foreach (var argument in new[] { "gateway", FrnClientFiles.NetConfig, "--hardware", "--allow-remote" })
                        process.StartInfo.ArgumentList.Add(argument);
                }
                else
                {
                    process.StartInfo.ArgumentList.Add("debug");
                    process.StartInfo.ArgumentList.Add(Path.Combine(destination, FrnClientFiles.AlterConfig));
                }
#endif
                process.EnableRaisingEvents = true;

                // Handler SINCRONI (no async void)
                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        window.AddLine(e.Data);
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        window.AddLine("ERR: " + e.Data);
                };

                process.Exited += (s, e) =>
                {
                    SafeFireAndForget(OnProcessExitedAsync(instance, process, window, command));
                };

                if (!process.Start())
                    throw new InvalidOperationException("Process.Start() ha restituito false");

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                rt.Proc = process;
                rt.LastStartAt = DateTimeOffset.UtcNow;

                status.payload = "Running";
                await _mqtt.PublishCommandState(status).ConfigureAwait(false);
                await _mqtt.PublishCommandState(command).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante l'avvio del processo FRN", ex);

                command.payload = "OFF";
                try { await _mqtt.PublishCommandState(command).ConfigureAwait(false); } catch { }

                // Riabilito PTT (best effort)
                try { await _mqtt.PublishDeviceAvailability(pttcmd, instance.Kind == FrnClientKind.AlterFrn ? "online" : "offline", Comunication.Base.eAvailabilityType.SingleSensor).ConfigureAwait(false); } catch { }
            }
            finally
            {
                rt.Gate.Release();
            }
        }

        async Task<bool> StopFrnProcess(Messages.Switch command, bool onlyRunning = false)
        {
            var instance = _mqtt.Instances[command.BaseName];
            var rt = instance.Runtime;

            await rt.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var process = rt.Proc;
                if (onlyRunning && (process == null || process.HasExited))
                    return true;

                var status = instance.GetStateFromDesc(SensorNames.StateFRN);
                var pttcmd = instance.GetCommandFromDesc(SensorNames.SwitchPTT.Name);

                if (process != null)
                {
                    rt.Stopping = true;
                    if (!process.HasExited)
                    {
                        Logger.Log(Logger.eLog.INFO, "Arresto processo FRN {0}", instance.Name);
                        if (OperatingSystem.IsLinux() && LibC.kill(process.Id, LibC.SIGTERM) == 0)
                        {
                            using var gracePeriod = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            try { await process.WaitForExitAsync(gracePeriod.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (gracePeriod.IsCancellationRequested) { }
                        }

                        if (!process.HasExited)
                        {
                            try { process.Kill(entireProcessTree: true); }
                            catch (InvalidOperationException) when (process.HasExited) { }
                            using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await process.WaitForExitAsync(exitTimeout.Token).ConfigureAwait(false);
                        }
                    }

                    rt.LogCts?.Cancel();
                    if (rt.TailTask != null)
                        await Task.WhenAny(rt.TailTask, Task.Delay(500)).ConfigureAwait(false);
                    rt.LogCts?.Dispose();
                    rt.LogCts = null;
                    rt.TailTask = null;
                    process.Dispose();
                    rt.Proc = null;

                    var pidFile = Path.Combine(Path.GetTempPath(), instance.Name, "frnclient.pid");
                    try { if (File.Exists(pidFile)) File.Delete(pidFile); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Logger.Log(Logger.eLog.WARNING, $"Impossibile rimuovere il PID file di '{instance.Name}'.", ex);
                    }
                }

                status.payload = "Stopped";
                command.payload = "OFF";
                await _mqtt.PublishCommandState(status).ConfigureAwait(false);
                await _mqtt.PublishCommandState(command).ConfigureAwait(false);
                await _mqtt.PublishDeviceAvailability(pttcmd, instance.Kind == FrnClientKind.AlterFrn ? "online" : "offline", Comunication.Base.eAvailabilityType.SingleSensor).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or AggregateException or NotSupportedException)
            {
                Logger.Log(Logger.eLog.ERROR, $"Errore durante l'arresto della sessione FRN '{instance.Name}'.", ex);
                return false;
            }
            finally
            {
                rt.Stopping = false;
                rt.Gate.Release();
            }
        }

        async Task OnProcessExitedAsync(Instance instance, Process process, SlidingLogWindow window, Messages.Switch command)
        {
            var rt = instance.Runtime;

            await rt.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Se non è il processo corrente, ignora
                if (!ReferenceEquals(rt.Proc, process))
                    return;

                var status = instance.GetStateFromDesc(SensorNames.StateFRN);
                var log = instance.GetStateFromDesc(SensorNames.Log);
                var pttcmd = instance.GetCommandFromDesc(SensorNames.SwitchPTT.Name);
                var wtdcmd = instance.GetCommandFromDesc(SensorNames.SwitchWatchdog.Name);

                int exitCode;
                try { exitCode = process.ExitCode; } catch { exitCode = -1; }

                var wasManagedStop = rt.Stopping;

                if (wasManagedStop)
                {
                    Logger.Log(Logger.eLog.DEBUG, "Processo istanza FRN {0} chiuso durante arresto gestito", instance.Name);
                    status.payload = "Stopped";
                }
                else
                {
                    if (exitCode == 0)
                    {
                        Logger.Log(Logger.eLog.INFO, "Processo istanza FRN {0} chiuso correttamente", instance.Name);
                        status.payload = "Stopped";
                    }
                    else
                    {
                        Logger.Log(Logger.eLog.ERROR, "Processo istanza FRN {0} chiuso con codice di errore {1}", instance.Name, exitCode);
                        status.payload = "Error | CODE -> " + exitCode;

                        log.payload = "ERROR|" + window.Snapshot();
                        try { await _mqtt.PublishCommandState(log).ConfigureAwait(false); } catch { }
                    }
                }

                // Spegni switch
                command.payload = "OFF";

                // Cleanup log/task
                try { rt.LogCts?.Cancel(); } catch { }
                try
                {
                    if (rt.TailTask != null)
                        await Task.WhenAny(rt.TailTask, Task.Delay(500)).ConfigureAwait(false);
                }
                catch { }

                try { rt.LogCts?.Dispose(); } catch { }
                rt.LogCts = null;
                rt.TailTask = null;

                // Cleanup processo
                try { process.Dispose(); } catch { }
                rt.Proc = null;

                // Se era stop gestito, chiudi lo stato “Stopping”
                if (wasManagedStop)
                    rt.Stopping = false;

                // Riabilito PTT
                try { await _mqtt.PublishDeviceAvailability(pttcmd, instance.Kind == FrnClientKind.AlterFrn ? "online" : "offline", Comunication.Base.eAvailabilityType.SingleSensor).ConfigureAwait(false); } catch { }

                await _mqtt.PublishCommandState(status).ConfigureAwait(false);
                await _mqtt.PublishCommandState(command).ConfigureAwait(false);

                // Watchdog: solo se NON era stop gestito
                if (!wasManagedStop && rt.WatchdogEnabled && !RestartInProgress)
                {
                    await MaybeScheduleWatchdogRestartAsync(
                        instance: instance,
                        rt: rt,
                        cmd: command,
                        wtd: (Messages.Switch)wtdcmd,
                        log: (Log)log,
                        startAsync: StartFrnProcess).ConfigureAwait(false);
                }
            }
            finally
            {
                rt.Gate.Release();
            }
        }

        async Task MaybeScheduleWatchdogRestartAsync(
            Instance instance,
            FrnRuntime rt,
            Messages.Switch cmd,
            Messages.Switch wtd,
            Messages.Log log,
            Func<Messages.Switch, bool, Task> startAsync)
        {
            // Deve essere chiamato col Gate già acquisito
            if (rt.Stopping || !rt.WatchdogEnabled)
                return;

            var now = DateTimeOffset.UtcNow;

            // Se aveva girato abbastanza a lungo, azzera streak
            if (rt.LastStartAt.HasValue && (now - rt.LastStartAt.Value) >= WatchdogPolicy.StableRunResetsStreak)
            {
                rt.CrashStreak = 0;
                rt.FirstCrashInWindow = null;
            }

            // Finestra crash
            if (rt.FirstCrashInWindow == null || (now - rt.FirstCrashInWindow.Value) > WatchdogPolicy.CrashWindow)
            {
                rt.FirstCrashInWindow = now;
                rt.CrashStreak = 0;
            }

            rt.CrashStreak++;

            if (rt.CrashStreak >= WatchdogPolicy.MaxCrashesInWindow)
            {

                try
                {
                    Logger.Log(Logger.eLog.ERROR,
                        "Watchdog DISABILITATO per {0}: {1} crash entro {2}",
                        instance.Name, rt.CrashStreak, WatchdogPolicy.CrashWindow);

                    rt.WatchdogEnabled = false;
                    wtd.payload = "OFF";
                    await _mqtt.PublishCommandState(wtd).ConfigureAwait(false);

                    log.payload = $"WATCHDOG|DISABLED|crashStreak={rt.CrashStreak}|window={WatchdogPolicy.CrashWindow}";
                    await _mqtt.PublishCommandState(log).ConfigureAwait(false);
                }
                catch { }
                return;
            }

            var delay = WatchdogPolicy.BackoffFor(rt.CrashStreak);

            Logger.Log(Logger.eLog.WARNING,
                "Watchdog: restart di {0} tra {1} (crash streak={2})",
                instance.Name, delay, rt.CrashStreak);

            if (rt.PendingRestartTask != null && !rt.PendingRestartTask.IsCompleted)
                return;

            rt.PendingRestartTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay).ConfigureAwait(false);

                    // Ricontrollo “cancellabile”
                    await rt.Gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (rt.Stopping || !rt.WatchdogEnabled)
                            return;
                    }
                    finally
                    {
                        rt.Gate.Release();
                    }

                    cmd.payload = "ON";
                    await startAsync(cmd, true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Log(Logger.eLog.ERROR, "Watchdog restart fallito per {0}", ex);
                }
            });
        }

        async Task ResetWatchdog(string baseName)
        {
            var instance = _mqtt.Instances[baseName];
            var rt = instance.Runtime;

            //await rt.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                //rt.WatchdogEnabled = true;
                rt.CrashStreak = 0;
                rt.FirstCrashInWindow = null;

                Logger.Log(Logger.eLog.INFO, "Watchdog resettato per {0}", instance.Name);

                // opzionale: aggiorna stato
                var status = instance.GetStateFromDesc(SensorNames.StateFRN);
                // se il processo non sta girando, lascia Stopped; altrimenti Running
                status.payload = (rt.Proc != null && !rt.Proc.HasExited) ? "Running" : "Stopped";
                try { await _mqtt.PublishCommandState(status).ConfigureAwait(false); } catch { }
            }
            finally
            {
                //rt.Gate.Release();
            }
        }

        //        async Task StartFrnProcess(Messages.Switch command)
        //        {

        //            var instance = _mqtt.Instances[command.BaseName];
        //            var logcmd = instance.GetCommandFromDesc(SensorNames.SwitchLOG.Name);
        //            var pttcmd = instance.GetCommandFromDesc(SensorNames.SwitchPTT.Name);
        //            var status = instance.GetStateFromDesc(SensorNames.StateFRN);
        //            var log = instance.GetStateFromDesc(SensorNames.Log);

        //            try
        //            {

        //                if (instance.Process != null)
        //                {
        //                    Logger.Log(Logger.eLog.WARNING, "Tentativo di avvio di processo {0} già avviato", instance.Name);
        //                    status.payload = "Running";
        //                    await _mqtt.PublishCommandState(status);
        //                    await _mqtt.PublishCommandState(command);
        //                    return;
        //                }

        //                Logger.Log(Logger.eLog.INFO, "Avvio processo FRN {0}", instance.Name);

        //                //disattivo comando PTT
        //                await _mqtt.PublishDeviceAvailability(pttcmd, "offline", true);

        //                var process = new Process();
        //                process.StartInfo = new ProcessStartInfo
        //                {
        //#if TEST
        //                    FileName = "/tmp/" + instance.Name + "/test.exe", // "/FRNClient",
        //                                                                      //Arguments = "debug /tmp/" + instance.Name + "/frnconsole.cfg.unix",
        //                    UseShellExecute = false,
        //                    RedirectStandardOutput = true,
        //                    //CreateNoWindow = true
        //#else
        //                    FileName = "/tmp/" + instance.Name + "/FRNClient_" + instance.Name,
        //                    Arguments = "debug /tmp/" + instance.Name + "/frnconsole.cfg.unix",
        //                    UseShellExecute = false,
        //                    RedirectStandardOutput = true,
        //                    CreateNoWindow = true
        //#endif
        //                };
        //                process.EnableRaisingEvents = true;

        //                var window = new SlidingLogWindow(maxLines: 200);
        //                var cts = new CancellationTokenSource();
        //                instance.LogCancellationToken = cts;

        //                // Avvia publisher tail (250ms)
        //                _ = RunTailPublisherAsync(
        //                    window,
        //                    publishMqttAsync: _mqtt.PublishCommandState,
        //                    logcmd: logcmd,
        //                    state: log,
        //                    interval: TimeSpan.FromMilliseconds(250),
        //                    ct: cts.Token);

        //                process.OutputDataReceived += async (s, e) =>
        //                {
        //                    if (!string.IsNullOrEmpty(e.Data))
        //                    {
        //                        window.AddLine(e.Data);
        //                    }
        //                };

        //                process.Exited += async (s, e) =>
        //                {
        //                    if (instance.Process == null)
        //                    {
        //                        Logger.Log(Logger.eLog.DEBUG, "Processo istanza FRN {0} chiuso durante arresto gestito", instance.Name);
        //                        status.payload = "Stopped";
        //                        await _mqtt.PublishCommandState(status);
        //                        await _mqtt.PublishCommandState(command);
        //                    }
        //                    else
        //                    {
        //                        var exitCode = process.ExitCode;

        //                        if (exitCode == 0)
        //                        {
        //                            Logger.Log(Logger.eLog.INFO, "Processo istanza FRN {0} chiuso correttamente", instance.Name);
        //                            status.payload = "Stopped";
        //                        }
        //                        else
        //                        {
        //                            Logger.Log(Logger.eLog.ERROR, "Processo istanza FRN {0} chiuso con codice di errore {1}", instance.Name, exitCode);
        //                            status.payload = "Error | CODE -> " + exitCode;

        //                            log.payload = "ERROR|" + window.Snapshot();
        //                            await _mqtt.PublishCommandState(log);
        //                        }

        //                        command.payload = "OFF";
        //                        try
        //                        {
        //                            cts.Cancel();
        //                            cts.Dispose();
        //                        }
        //                        catch { }
        //                        try
        //                        {
        //                            process.Dispose();

        //                            // riabilito pulsante PTT
        //                            await _mqtt.PublishDeviceAvailability(pttcmd, "online", true);

        //                        }
        //                        catch { }
        //                        instance.Process = null;
        //                        instance.LogCancellationToken = null;

        //                        await _mqtt.PublishCommandState(status);
        //                        await _mqtt.PublishCommandState(command);
        //                    }
        //                };

        //                process.Start();  //start the process
        //                process.BeginOutputReadLine();

        //                instance.Process = process;
        //                status.payload = "Running";
        //                await _mqtt.PublishCommandState(status);
        //                await _mqtt.PublishCommandState(command);

        //            }
        //            catch (Exception ex)
        //            {
        //                Logger.Log(Logger.eLog.FATAL, "Errore durante l'avvio del processo FRN", ex);
        //                command.payload = "OFF";
        //                await _mqtt.PublishCommandState(command);
        //                // riabilito pulsante PTT
        //                await _mqtt.PublishDeviceAvailability(pttcmd, "online", true);
        //            }
        //        }

        //        async Task StopFrnProcess(Messages.Switch command)
        //        {

        //            var instance = _mqtt.Instances[command.BaseName];
        //            var status = instance.GetStateFromDesc(SensorNames.StateFRN);
        //            var pttcmd = instance.GetCommandFromDesc(SensorNames.SwitchPTT.Name);

        //            try
        //            {

        //                if (instance.Process == null)
        //                {
        //                    Logger.Log(Logger.eLog.WARNING, "Tentativo di arresto di processo {0} già arrestato", instance.Name);
        //                    status.payload = "Stopped";
        //                    await _mqtt.PublishCommandState(status);
        //                    await _mqtt.PublishCommandState(command);
        //                    return;
        //                }

        //                Logger.Log(Logger.eLog.INFO, "Arresto processo FRN {0}", instance.Name);

        //                try
        //                {
        //                    var finished = false;
        //                    if (OperatingSystem.IsLinux())
        //                    {
        //                        LibC.kill(instance.Process.Id, LibC.SIGTERM);
        //                        var waitTask = instance.Process.WaitForExitAsync();
        //                        finished = await Task.WhenAny(waitTask, Task.Delay(TimeSpan.FromSeconds(2))) == waitTask;
        //                    }

        //                    if (!finished && !instance.Process.HasExited)
        //                    {
        //                        instance.Process.Kill();
        //                        await instance.Process.WaitForExitAsync();
        //                    }
        //                    instance.Process.Dispose();

        //                    var pidFile = "/tmp/" + instance.Name + "/frnclient.pid";
        //                    if (File.Exists(pidFile))
        //                        File.Delete(pidFile);

        //                }
        //                catch { }
        //                try
        //                {
        //                    Task.Delay(500).Wait();
        //                    instance.LogCancellationToken.Cancel();
        //                    instance.LogCancellationToken.Dispose();
        //                }
        //                catch { }

        //                instance.LogCancellationToken = null;
        //                instance.Process = null;
        //                status.payload = "Stopped";
        //                await _mqtt.PublishCommandState(status);
        //                await _mqtt.PublishCommandState(command);

        //                // riabilito pulsante PTT
        //                await _mqtt.PublishDeviceAvailability(pttcmd, "online", true);
        //            }
        //            catch (Exception ex)
        //            {
        //                Logger.Log(Logger.eLog.FATAL, "Errore durante l'arresto del processo FRN", ex);
        //                command.payload = "ON";
        //                await _mqtt.PublishCommandState(command);
        //            }
        //        }

        #endregion

        async Task SnapPhoto(Messages.PhotoCommand command)
        {
            try
            {
                var instance = _mqtt.Instances[command.BaseName];
                var logcmd = instance.GetCommandFromDesc(SensorNames.SwitchLOG.Name);
                var result = instance.GetStateFromDesc(SensorNames.PhotoResult);
                var log = instance.GetStateFromDesc(SensorNames.Log);
                var camera = (Messages.Camera)instance.Devices.FirstOrDefault(d => d.desc == SensorNames.Camera);

                // disabilita comando
                await _mqtt.PublishDeviceAvailability(command, "offline", Comunication.Base.eAvailabilityType.SingleSensor);

                Logger.Log(Logger.eLog.INFO, "Scatto foto per Istanza {0}", instance.Name);

                var args =
                    $"-f video4linux2 " +
                    $"-video_size {instance.CameraConfig.Width}x{instance.CameraConfig.Height} " +
                    $"-i {instance.CameraConfig.Device} " +
                    $"-frames:v 1 -f image2pipe -vcodec mjpeg -";

                var psi = new ProcessStartInfo("ffmpeg", args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi)!;

                using var ms = new MemoryStream();
                await process.StandardOutput.BaseStream.CopyToAsync(ms);
                await process.WaitForExitAsync();

                var exitCode = process.ExitCode;

                if (exitCode == 0)
                {
                    Logger.Log(Logger.eLog.INFO, "Foto per istanza {0} scattata correttamente", instance.Name);
                    result.payload = "Ok " + DateTime.Now;

                    camera.payload = ms.ToArray();
                    await _mqtt.PublishCameraImage(camera);

                }
                else
                {
                    Logger.Log(Logger.eLog.ERROR, "Foto per istanza {0} non scattata con codice di errore {1}", instance.Name, exitCode);
                    result.payload = "Error " + exitCode;

                    log.payload = "ERROR|" + await process.StandardError.ReadToEndAsync();
                    await _mqtt.PublishCommandState(log);
                }

                await _mqtt.PublishCommandState(result);

                // disabilita comando
                await _mqtt.PublishDeviceAvailability(command, "online", Comunication.Base.eAvailabilityType.SingleSensor);

            }
            catch (Exception ex)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante l'avvio del processo FRN", ex);
                //command.payload = "OFF";
                //await _mqtt.PublishCommandState(command);
            }
        }

        static CancellationTokenSource _PttTestCancellation;

        async Task TestPTT(Messages.Switch command)
        {

            var instance = _mqtt.Instances[command.BaseName];
            var switchFRN = instance.GetCommandFromDesc(SensorNames.SwitchFRN.Name);

            if (string.IsNullOrEmpty(instance.PttConfig))
            {
                Logger.Log(Logger.eLog.WARNING, $"Test PTT non disponibile per '{instance.Name}': nessuna configurazione PTT compatibile.");
                command.payload = "OFF";
                await _mqtt.PublishCommandState(command);
                return;
            }

            try
            {
                if (command.payload == "OFF")
                {
                    if (_PttTestCancellation != null)
                        _PttTestCancellation.Cancel();
                    return;
                }

                // disabilito switch FRN
                await _mqtt.PublishDeviceAvailability(switchFRN, "offline", Comunication.Base.eAvailabilityType.SingleSensor);

                // imposto lo stato del comando
                command.payload = "ON";
                await _mqtt.PublishCommandState(command);


                _PttTestCancellation = new CancellationTokenSource();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_PttTestCancellation.Token, _cts.Token);

                Logger.Log(Logger.eLog.INFO, "Test PTT per Istanza {0}", instance.Name);

                // Esegui test PTT qui
                var tmp = instance.PttConfig.Split(':');

                switch (tmp[0])
                {
                    case "COM":
                        {
                            //#PTT=COM:/dev/ttyUSB0:RTS
                            //#PTT=COM:/dev/ttyUSB0:RTS:N
                            //#PTT=COM:/dev/ttyUSB0:RTS:NORMAL
                            //#PTT=COM:/dev/ttyUSB0:RTS:I
                            //#PTT=COM:/dev/ttyUSB0:RTS:INVERTED

                            bool oldserialvalue = false;

                            var portName = tmp[1];
                            var signal = tmp[2];
                            var activeHigh = (tmp.Length == 3 || tmp[3] == "N" || tmp[3] == "NORMAL") ? true : false;
                            using (var serialPort = new System.IO.Ports.SerialPort(portName))
                            {
                                serialPort.Open();
                                switch (signal)
                                {
                                    case "RTS":
                                        oldserialvalue = serialPort.RtsEnable;
                                        serialPort.RtsEnable = activeHigh;
                                        Logger.Log(Logger.eLog.INFO, "Impostazione RTS su {0}", activeHigh ? "HIGH" : "LOW");
                                        break;
                                    case "DTR":
                                        oldserialvalue = serialPort.DtrEnable;
                                        serialPort.DtrEnable = activeHigh;
                                        Logger.Log(Logger.eLog.INFO, "Impostazione DTR su {0}", activeHigh ? "HIGH" : "LOW");
                                        break;
                                    default:
                                        Logger.Log(Logger.eLog.ERROR, "Segnale non supportato per test PTT: {0}", signal);
                                        break;
                                }

                                try
                                {
                                    await Task.Delay(TimeSpan.FromSeconds(10), cts.Token);
                                }
                                catch (TaskCanceledException) { }

                                switch (signal)
                                {
                                    case "RTS":
                                        serialPort.RtsEnable = oldserialvalue;
                                        break;
                                    case "DTR":
                                        serialPort.DtrEnable = oldserialvalue;
                                        break;
                                }

                                serialPort.Close();
                            }
                        }
                        break;

                    case "GPIO":
                        {
                            //#PTT=GPIO:4:gpio4
                            //#PTT=GPIO:4:gpio4:N
                            //#PTT=GPIO:4:gpio4:NORMAL
                            //#PTT=GPIO:4:gpio4:I
                            //#PTT=GPIO:4:gpio4:INVERTED
                            var gpioNum = int.Parse(tmp[1]);
                            var gpioName = tmp[2];
                            var activeValue = (tmp.Length == 3 || tmp[3] == "N" || tmp[3] == "NORMAL") ? PinValue.High : PinValue.Low;

                            using var controller = new GpioController();
                            controller.OpenPin(gpioNum, PinMode.Output);

                            Logger.Log(Logger.eLog.INFO, "Impostazione PIN {0} su {0}", gpioNum, activeValue == PinValue.High ? "HIGH" : "LOW");

                            var oldValue = controller.Read(gpioNum);
                            controller.Write(gpioNum, PinValue.High);

                            try
                            {
                                await Task.Delay(TimeSpan.FromSeconds(10), cts.Token);

                                // se scatta il timeout ripubblica il comando
                                command.payload = "OFF";
                                await _mqtt.PublishCommand(command);
                            }
                            catch (TaskCanceledException) { }

                            controller.Write(gpioNum, oldValue);
                            controller.ClosePin(gpioNum);

                            break;
                        }
                }
                command.payload = "OFF";
                await _mqtt.PublishCommandState(command);
                //await _mqtt.publishco

                // riabilito switch FRN
                await _mqtt.PublishDeviceAvailability(switchFRN, "online", Comunication.Base.eAvailabilityType.SingleSensor);

            }
            catch (Exception ex)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore durante il test PTT", ex);
                command.payload = "OFF";
                await _mqtt.PublishCommandState(command);
                // riabilito switch FRN
                await _mqtt.PublishDeviceAvailability(switchFRN, "online", Comunication.Base.eAvailabilityType.SingleSensor);
            }
        }

        private async Task RunTailPublisherAsync(
            SlidingLogWindow window,
            Func<Messages.IState, Task> publishMqttAsync,
            Messages.Command logcmd,
            Messages.IState state,
            TimeSpan interval,
            CancellationToken ct)
        {

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, ct);

                    // Pubblica solo se è arrivato qualcosa
                    if (!window.TryConsumeDirtyFlag())
                        continue;

                    // e se il log è attivo
                    if (logcmd.payload != "ON")
                        continue;

                    state.payload = window.Snapshot();
                    await publishMqttAsync(state);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

    }
}
