using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Control
{
    public class ClientPresence : Data
    {
        public string status { get; set; }
        public long ts { get; set; }
        public string machine { get; set; } = Environment.MachineName;
        public string version { get; set; } = Utils.Common.ApplicationVersion;
        public bool SupportsFrnNet { get; set; }

        public override string Topic => "frnra/control/presence/" + Client;

    }
}
