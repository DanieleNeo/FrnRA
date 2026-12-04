using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public abstract class Command : Abstract
    {
        public Command(string name, string desc, string type) : base(name, desc, type)
        {
        }

        //public string payload_available { get => "online"; }
        //public string payload_not_available { get => "offline"; }
        public abstract string command_topic { get; }

    }
}
