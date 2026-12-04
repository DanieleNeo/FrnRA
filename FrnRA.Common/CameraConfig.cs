using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Common
{
    public sealed record CameraConfig
    {
        public bool Enabled { get; init; }
        public string Device { get; init; } = "/dev/video0";
        public int Width { get; init; }
        public int Height { get; init; }
    }
}
