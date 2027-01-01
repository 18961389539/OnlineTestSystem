using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem.Device
{
    /// <summary>
    /// 温湿度接口
    /// </summary>
    public interface ITempHumiDev
    {
        bool ReadValue(SerialPort m_locCOM, ref tpDWSPT5WVal tpVal);        
    }
}
