using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Server
{
    record Options(string path, string filter, bool include_subdirectories, int debounce_ms, Mqtt mqtt);

    record Mqtt(
        string host,
        int port,
        bool use_tls,
        string username,
        string password,
        bool clean_session,
        int keepalive_seconds);


}
