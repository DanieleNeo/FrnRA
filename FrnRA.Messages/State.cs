using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class State : Abstract, IState
    {

        public State(string name, string desc, string type = null)
            : base(name, desc, (type == null) ? desc.Replace(" ", "_") : type)
        {
            this.retain = false;
            this.DiscoveryTopic = "homeassistant/sensor/" + unique_id + "/config";
            availability.Add(new Availability { topic = "frnra/" + base.name + "/" + type + "/availability" });
        }

        public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_" + type; }
        public virtual string icon { get => "mdi:information-outline"; }
        public string state_topic { get => "frnra/" + base.name + "/" + type + "/state"; }

    }
}
