using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Button : Command
    {
        public Button(string name, string desc, string type) : base(name, desc, type)
        {
            this.retain = false;
            this.DiscoveryTopic = "homeassistant/button/" + unique_id + "/config";
            availability.Add(new Availability { topic = "frnra/" + base.name + "/" + type + "/availability" });
        }

        public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_"+type; }
        public override string command_topic { get => "frnra/" + base.name + "/switch/reboot"; }
        public string payload_press { get => "RESTART"; }

     
    }
}
