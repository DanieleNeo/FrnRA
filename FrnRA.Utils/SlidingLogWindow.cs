using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Utils
{
    public sealed class SlidingLogWindow
    {
        private readonly int _maxLines;
        private readonly Queue<string> _lines;
        private readonly object _lock = new();

        // “dirty” = sono arrivate nuove righe dall’ultimo publish del tail
        private bool _dirty;

        public SlidingLogWindow(int maxLines)
        {
            if (maxLines <= 0) throw new ArgumentOutOfRangeException(nameof(maxLines));
            _maxLines = maxLines;
            _lines = new Queue<string>(maxLines);
        }

        public void AddLine(string line)
        {
            if (line is null) return;

            lock (_lock)
            {
                _lines.Enqueue(line);

                while (_lines.Count > _maxLines)
                    _lines.Dequeue();

                _dirty = true;
            }
        }

        /// <summary>
        /// Ritorna il testo multi-linea (ultime N righe).
        /// </summary>
        public string Snapshot()
        {
            lock (_lock)
            {
                // Se vuoi includere timestamp, fallo prima di chiamare AddLine,
                // così qui è solo join.
                var sb = new StringBuilder(capacity: _lines.Count * 80);
                foreach (var l in _lines)
                {
                    sb.AppendLine(l);
                }
                return sb.ToString();
            }
        }

        public bool TryConsumeDirtyFlag()
        {
            lock (_lock)
            {
                if (!_dirty) return false;
                _dirty = false;
                return true;
            }
        }
    }
}
