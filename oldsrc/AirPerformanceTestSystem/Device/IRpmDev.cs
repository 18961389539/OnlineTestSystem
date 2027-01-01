using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem.Device
{
    public interface IRpmDev
    {
        bool ReadOnePulse(SerialPort m_locCOM, int intAddress, int XNum, ref UInt16 uint16Pulse);
    }
}
