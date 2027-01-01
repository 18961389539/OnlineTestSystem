using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.IO.Ports;
using System.IO;
using System.Threading;

namespace AirPerformanceTestSystem.Device
{
    /// <summary>
    /// DWSPT5W温湿度计通讯类
    /// </summary>
   public class DWSPT5W:ITempHumiDev
    { 
       private const string DWSPT5W_READCMD = "010400000004F1C9"; 
       
     /// <summary>
     /// 读取温湿度数据
     /// </summary>
     /// <param name="m_locCOM">串口号</param>
     /// <param name="tpVal">温度数据结构</param>
     /// <returns>读取是否成功</returns>
       public bool ReadValue(SerialPort m_locCOM, ref tpDWSPT5WVal tpVal)
       {
            lock(GlobalPara.lockobjectDWSPT5W)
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
                    byte[] m_btOutput = DataConvertUtility.HexStringToByte(DWSPT5W_READCMD);
                Retry:
                    m_locCOM.DiscardInBuffer();
                    m_locCOM.Write(m_btOutput, 0, m_btOutput.Length);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                // MessageBox.Show("DWSPT5W_ReadValue串口通讯失败");
                                GlobalPara.SaveFailLog("DWSPT5W_ReadValue串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 13);

                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    tpVal.Atmo_Pressure = (btBuff[3] * 256 + btBuff[4]) / 100.0f;  //读到的数据单位hpa,hpa转kpa再除以10
                    tpVal.Temperature = (btBuff[5] * 256 + btBuff[6]) / 10.0f;     //读到的数据除以10是温度值
                    tpVal.Humidity = (btBuff[7] * 256 + btBuff[8]) / 10.0f;       //读到的数据除以10是湿度值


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
