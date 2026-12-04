using FrnRA.Common;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Switch : Command, IState
    {
        public Switch(string name, string desc, string type) : base(name, desc, type)
        {
            this.retain = true;
            this.DiscoveryTopic = "homeassistant/switch/" + unique_id + "/config";
            availability.Add(new Availability { topic = "frnra/" + base.name + "/" + type + "/availability" });
        }

        public new string name { get => base.name + " " + desc; }
        public new string unique_id { get => base.unique_id + "_" + type; }

        public override string command_topic { get => "frnra/" + base.name + "/" + type + "/set"; }
        // Il sensore Log usa gia' /log/state per il suo payload JSON.
        public string state_topic => $"frnra/{base.name}/{(type == SensorNames.SwitchLOG.Type ? "logging" : type)}/state";
        public string payload_on { get => "ON"; }
        public string payload_off { get => "OFF"; }
        public string state_on { get => "ON"; }
        public string state_off { get => "OFF"; }
        public bool optimistic { get => false; }
        public int qos { get => 1; }

        public override string DefaultPayload => payload_off;
    }
}
