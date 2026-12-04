using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages
{
    public interface IState
    {
        string payload { get; set; }
        string state_topic { get; }
        string DefaultPayload { get; }

    }
}
