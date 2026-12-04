using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Common
{
    public sealed class FrnRuntime
    {
        public readonly SemaphoreSlim Gate = new(1, 1);

        public Process Proc;
        public CancellationTokenSource LogCts;
        public Task TailTask;

        public volatile bool Stopping;

        // Watchdog
        public bool WatchdogEnabled = true;
        public int CrashStreak = 0;
        public DateTimeOffset? FirstCrashInWindow;
        public DateTimeOffset? LastStartAt;
        public Task PendingRestartTask;
    }
}
