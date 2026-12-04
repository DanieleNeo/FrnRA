using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Camera : Abstract
    {
        public Camera(string name, string desc, string type = "camera") : base(name, desc, type)
        {
            this.retain = true;
            this.DiscoveryTopic = "homeassistant/camera/" + unique_id + "/config";
            availability.Add(new Availability { topic = "frnra/" + base.name + "/camera/availability" });
        }

        public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_" + type; }

        public string topic { get => "frnra/" + base.name + "/camera/image"; }

        [JsonIgnore]
        public new byte[] payload { get; set; }
        //public string payload_available { get => "online"; }
        //public string payload_not_available { get => "offline"; }
    }
}
