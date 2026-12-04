using FrnRA.Messages.Control;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Converters
{
    public class JsonMessageConverter : FrnRA.Utils.JsonCreationConverter<Data>
    {
        protected override Data Create(Type objectType, JObject jObject)
        {
            switch (jObject["$type"].Value<string>().Split(',')[0])
            {
                //
                // COMANDI
                //

                case string tmp when tmp == typeof(ClientStart).FullName.ToString():
                    return new ClientStart();
                case string tmp when tmp == typeof(ClientNotify).FullName.ToString():
                    return new ClientNotify();
                case string tmp when tmp == typeof(ClientPresence).FullName.ToString():
                    return new ClientPresence();
            }
            return null;
        }
    }
}
