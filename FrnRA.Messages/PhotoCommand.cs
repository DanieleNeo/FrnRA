using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class PhotoCommand : Command
    {
        public PhotoCommand(string name, string desc) : base(name, desc, "")
        {
            this.retain = false;
            this.DiscoveryTopic = "homeassistant/button/" + unique_id + "/config";
            availability.Add(new Availability { topic = "frnra/" + base.name + "/camera/availability" });
        }

        public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_snap"; }
        public override string command_topic { get => "frnra/" + base.name + "/camera/snap/set"; }
        public string payload_press { get => "PRESS"; }
    }
}
