using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Control
{
    public class ClientNotify : Data
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        public List<FrnData> FrnDataList { get; set; } = new List<FrnData>();
    }
}
