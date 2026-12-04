using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FrnRA.Utils
{
    public sealed class ReentrantEventGate<T>
    {
        private readonly Channel<T> _ch;
        private readonly Func<T, Task> _handler;

        // gate asincrono
        private TaskCompletionSource<bool> _operationalTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        // 0 = non operativo, 1 = operativo
        private int _isOperational;

        public ReentrantEventGate(Func<T, Task> handler, int capacity = 10_000)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));

            var options = new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            };

            _ch = Channel.CreateBounded<T>(options);
        }

        public bool IsOperational => Volatile.Read(ref _isOperational) == 1;

        // Producer: sempre uguale
        public ValueTask EnqueueAsync(T evt, CancellationToken ct = default)
            => _ch.Writer.WriteAsync(evt, ct);

        /// <summary>Passa in stato OPERATIVO (ri-entrante).</summary>
        public void SetOperational()
        {
            if (Interlocked.Exchange(ref _isOperational, 1) == 1)
                return;

            Logger.Log(Logger.eLog.INFO, "ReentrantEventGate: stato OPERATIVO");

            _operationalTcs.TrySetResult(true);
        }

        /// <summary>Torna in stato NON OPERATIVO (ri-entrante).</summary>
        public void SetNonOperational()
        {
            if (Interlocked.Exchange(ref _isOperational, 0) == 0)
                return;

            Logger.Log(Logger.eLog.INFO, "ReentrantEventGate: stato NON OPERATIVO");

            // nuovo gate chiuso
            _operationalTcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>Consumer loop: parte una sola volta.</summary>
        public Task RunAsync(CancellationToken ct = default) => Task.Run(async () =>
        {
            await foreach (var evt in _ch.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // aspetta finché non è operativo
                await _operationalTcs.Task.ConfigureAwait(false);

                await _handler(evt).ConfigureAwait(false);
            }
        }, ct);

        public void Complete() => _ch.Writer.TryComplete();
    }
}
