using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public class Log : State
    {

        public class LogEntry
        {
            public string state { get; set; }
            public string log { get; set; }
        }

        public Log(string name, string desc, string type = null)
            : base(name, desc, (type == null) ? desc : type) { }

        public string value_template { get => "{{ value_json.log }}"; }
        public string json_attributes_topic { get => state_topic; }
        public override string icon { get => "mdi:text-long"; }
        public override string payload
        {
            get
            {
                if (base.payload == null)
                    return "";

                var pattern = "ERROR|";

                return JsonConvert.SerializeObject(new LogEntry
                {
                    state = base.payload.StartsWith(pattern) ? "ERROR" : "INFO",
                    log = base.payload.StartsWith(pattern) ? base.payload.Substring(pattern.Length) : base.payload
                }, Formatting.None,
                    new JsonSerializerSettings
                    {
                        NullValueHandling = NullValueHandling.Ignore
                    });
            }
            set => base.payload = value;
        }
    }
}
