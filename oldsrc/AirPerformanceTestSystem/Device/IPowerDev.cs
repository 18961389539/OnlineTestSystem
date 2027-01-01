using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem.Device
{
    /// <summary>
    /// 电源设备接口
    /// </summary>
    public interface IPowerDev
    {
        /// <summary>
        /// 读取当前输出电压值
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="iDecimalPlaces">小数位数</param>
        /// <param name="fV">电压值float</param>
        /// <returns></returns>
        bool ReadCurOutVol(SerialPort m_locCOM,int iDecimalPlaces, ref float fV);
        /// <summary>
        /// 设定目标电压值
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="iDecimalPlaces">小数位数</param>
        /// <param name="fV">电压值float</param>
        /// <returns></returns>
        bool SetTargetVol(SerialPort m_locCOM, int iDecimalPlaces, float fV);
        /// <summary>
        /// 电源输出
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="OnOff">true输出，false关闭输出</param>
        /// <returns></returns>
        bool PowerOutPut(SerialPort m_locCOM,bool OnOff);
    }
}
