using FrnRA.Utils;
using Newtonsoft.Json;

namespace FrnRA.Messages
{
    public abstract class Abstract
    {
        protected string type;

        public Abstract(string name, string desc, string type)
        {
            this.name = name;
            this.desc = desc;
            this.type = type.ToLower();
            this.device = new Device
            {
                name = name,
                identifiers = new string[] { "frnra_" + name.ToLower() }
            };
            availability.Add(new Availability { topic = "frnra/" + this.name + "/availability" });
            availability.Add(new Availability { topic = "frnra/" + this.name + "/started/availability" });
        }

        public string name { get; protected set; }
        public string unique_id { get => "frnra_" + this.name.ToLower(); }
        //public string availability_topic { get => "frnra/" + this.name + "/availability"; }
        public string availability_mode { get => "all"; }
        public List<Availability> availability { get; } = new();
        public Device device { get; } = new Device();
        public bool retain { get; protected set; }

        [JsonIgnore]
        public string BaseName { get => this.name; }
        [JsonIgnore]
        public string desc { get; protected set; }
        [JsonIgnore]
        public virtual string payload { get; set; }
        [JsonIgnore]
        public virtual string DefaultPayload { get; } = "";
        [JsonIgnore]
        public string DiscoveryTopic { get; protected set; }
        [JsonIgnore]
        public string DiscoveryPayload
        {
            get
            {
                return JsonConvert.SerializeObject(this, Formatting.None,
                    new JsonSerializerSettings
                    {
                        NullValueHandling = NullValueHandling.Ignore
                    });
            }
        }

        [JsonIgnore]
        public Availability availability_topic
        {
            get
            {
                return availability[0];
            }
        }

        [JsonIgnore]
        public Availability availability_started_topic
        {
            get
            {
                return  availability[1];
            }
        }

        [JsonIgnore]
        public Availability availability_sensor_topic
        {
            get
            {
                return (availability.Count == 3) ? availability[2] : null;
            }
        }
    }
}
