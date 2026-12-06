using FrnRA.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Control
{
    public class FrnData
    {
        public string Name { get; set; }
        public FrnClientKind Kind { get; set; }
        public CameraConfig Camera { get; set; }
        public FrnFiles Frn { get; set; }
        public FrnFiles Config { get; set; }
    }
}
