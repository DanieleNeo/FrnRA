//#define LOG_JSON

using FrnRA.Utils;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Control
{
    public abstract class Data
    {
        #region Serialization
        [JsonIgnore]
        public Type SerializeType => this.GetType();

        [JsonIgnore]
        public string Payload
        {
            get
            {
                var ret = (SerializeType != null) ?
                    JsonConvert.SerializeObject(this, SerializeType, Formatting.Indented, new JsonSerializerSettings
                    {
                        TypeNameHandling = TypeNameHandling.All
                    }) :
                    JsonConvert.SerializeObject(this, Formatting.Indented, new JsonSerializerSettings
                    {
                        TypeNameHandling = TypeNameHandling.All
                    });
#if LOG_JSON
                Logger.Log(Logger.eLog.DEBUG, ret);
#endif
                return ret;
            }
        }
        #endregion

        [JsonIgnore]
        public string Client { get; set; }

        [JsonIgnore]
        public bool Retain { get; set; } = false;

        [JsonIgnore]
        public virtual string Topic
        {
            get
            {
                if (string.IsNullOrEmpty(Client))
                    return "frnra/control/server";
                return "frnra/control/client/" + Client;
            }
        }
    }
}
