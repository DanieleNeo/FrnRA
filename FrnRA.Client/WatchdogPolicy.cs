using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Client
{
    static class WatchdogPolicy
    {
        public const int MaxCrashesInWindow = 3;
        public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan StableRunResetsStreak = TimeSpan.FromMinutes(5);

        public static TimeSpan BackoffFor(int crashStreak)
        {
            var seconds = crashStreak switch { 1 => 1, 2 => 3, 3 => 7, 4 => 15, _ => 30 };
            return TimeSpan.FromSeconds(seconds);
        }
    }
}
