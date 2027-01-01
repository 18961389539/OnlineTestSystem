using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem.Device
{
    public interface IPresureDev
    {
        bool ReadValue(SerialPort m_locCOM, ref Single douH);
        bool SwitchUnit(SerialPort m_locCOM, string strUnit);
        /// <summary>
        /// 真空度清零
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <returns></returns>
        bool Zero(SerialPort m_locCOM);
        string CurUint { get; set; }
    }
}
