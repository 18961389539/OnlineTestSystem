using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AirPerformanceTestSystem.Device
{
    /*
     '01030001000415C9 读取指令，返回 温度（1个寄存器）湿度（1个寄存器）光照（2个寄存器）大气压（1个寄存器）
    '温度=（读到的值-2000）/100 单位：摄氏度
    '湿度=读到的值/100  单位 %
    '气压=读到的值*10 单位：帕 Pa
     */

    /// <summary>
    /// 毕达斯物联 温湿度光照大气压噪音模块
    /// </summary>
    public class BdswlTemHP : ITempHumiDev
    {
        static object locObj=new object();
        private const string READCMD = "010300010005D409";
        /// <summary>
        /// 读取温湿度数据
        /// </summary>
        /// <param name="m_locCOM">串口号</param>
        /// <param name="tpVal">温度数据结构</param>
        /// <returns>读取是否成功</returns>
        public bool ReadValue(SerialPort m_locCOM, ref tpDWSPT5WVal tpVal)
        {
            lock (locObj)
            {
                bool result = false;
                int intRetryCount = 0;
                int iReRead = 0;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    byte[] m_btOutput = DataConvertUtility.HexStringToByte(READCMD);
                Retry:
                    m_locCOM.DiscardInBuffer();
                    m_locCOM.Write(m_btOutput, 0, m_btOutput.Length);
                    do
                    {
                       // Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {                               
                                GlobalPara.SaveFailLog("BdswlTemHP_ReadValue串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 15);

                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    tpVal.Temperature = (btBuff[3] * 256 + btBuff[4]-2000) / 100.0f;  //读到的数据单位hpa,hpa转kpa再除以10
                    tpVal.Humidity = (btBuff[5] * 256 + btBuff[6]) / 100.0f;     //'读到的数据除以100是湿度值
                    tpVal.Atmo_Pressure = (btBuff[11] * 256 + btBuff[12])*10 / 1000.0f;       // 读到的数据乘以10是大气压力，单位pa,pa转kpa再除以1000
                    if(tpVal.Atmo_Pressure>107 || tpVal.Atmo_Pressure<99)
                    {
                        tpVal.Atmo_Pressure = 101.39f;
                    }

                    result = true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.ToString());
                }
                return result;
            }
        }
    }
}
