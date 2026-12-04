using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Common
{
    public static class SensorNames
    {
        public class SwitchName
        {
            public string Name;
            public string Type;
        }

        public static readonly SwitchName SwitchFRN = new SwitchName { Name = "Instanza FRN", Type="run" };
        public static readonly SwitchName SwitchLOG = new SwitchName { Name = "Logging", Type = "log" };
        public static readonly SwitchName SwitchWatchdog = new SwitchName { Name = "Watchdog", Type = "watchdog" };
        public static readonly SwitchName SwitchPTT = new SwitchName { Name = "PTT Test", Type = "ptt" };
        public static readonly SwitchName ButtonReboot = new SwitchName { Name = "Reboot", Type = "reboot" };
        public const string PhotoCommand = "Scatta foto";
        public const string StateFRN = "Stato FRN";
        public const string Log = "Log";
        public const string PhotoResult = "Risultato foto";
        public const string Camera = "Camera";
    }
}
