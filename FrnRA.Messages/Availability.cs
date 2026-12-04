using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Availability
    {
        public string topic { get; set; }
        public string payload_available { get => "online"; }
        public string payload_not_available { get => "offline"; }
    }
}
