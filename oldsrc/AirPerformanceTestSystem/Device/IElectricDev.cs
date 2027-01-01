using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem.Device
{
    public interface IElectricDev
    {
        bool ReadElecPara(SerialPort m_locCOM, ref tpZW3414DVals tpzw3414DVal);
    }
}
