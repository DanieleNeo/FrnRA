using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class PhotoResult : State
    {

        public PhotoResult(string name, string desc) : base(name, desc, "camera")
        {
            this.retain = false;
            this.DiscoveryTopic = "homeassistant/sensor/" + unique_id + "/config";
            availability_sensor_topic.topic = "frnra/" + name + "/camera/snap/availability";
        }

        //public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_snap_result"; }
        public override string icon { get => "mdi:camera-check"; }
    }
}
