using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Common
{
    public sealed class FrnInstanceConfig : ClientConfig
    {
        public string Url { get; set; }

        public CameraConfig Camera { get; set; }
    }
}
