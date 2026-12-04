using FrnRA.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Device
    {
        public string[] identifiers { get; set; }
        public string name { get; set; }
        public string manufacturer { get; } = "NS";
        public string model { get; } = "FrnRA";
        public string sw_version { get; } = Utils.Common.ApplicationVersion;
    }
}
