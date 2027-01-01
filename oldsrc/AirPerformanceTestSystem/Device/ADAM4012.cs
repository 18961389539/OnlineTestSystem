using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.IO.Ports;
using System.IO;
using System.Windows.Forms;
using System.Xml.Linq;

namespace AirPerformanceTestSystem.Device
{

    /// <summary>
    /// 横河负压表电流读取模块
    /// </summary>
    public class ADAM4012:IPresureDev
    {
        public string CurUint { get; set; }

        //ASCII通讯指令
        //  发送  #01+回车换行
        //  接收  >+1.4567
        // 负压表量程 0-50KP 对应4-20ma电流  (负压-(-50))/(电流-4)=50/(20-4)  负压=50*(电流-4)/(20-4)-50
        /// <summary>
        /// 读取ADAM4012电流值，直接换算成真空度值
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="flVacu"></param>
        /// <returns></returns>
        public bool ReadValue(SerialPort m_locCOM, ref float flVacu)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                int intRetryTimes = 0;
                int intReRead = 0;
                string strOutput = "#01\r";// +Environment.NewLine;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }

                    byte[] m_btOutPut = Encoding.ASCII.GetBytes(strOutput);
                Retry:
                    strOutput = Encoding.ASCII.GetString(m_btOutPut);

                    m_locCOM.DiscardInBuffer();
                    //m_locCOM.Write(m_btOutPut, 0, m_btOutPut.Length);
                    m_locCOM.Write(strOutput);
                    do
                    {
                        // Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryTimes += 1;
                        if (intRetryTimes >= 50)
                        {
                            intReRead += 1;

                            if (intReRead >= 3)
                            {
                                GlobalPara.SaveFailLog("ADAM4012_ReadValue串口通信超时");
                                //MessageBox.Show("ADAM4012_ReadValue串口通信超时");
                                return false;
                            }
                            intRetryTimes = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 9);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    string strCur = Encoding.ASCII.GetString(btBuff);

                    float flCur = float.Parse(strCur.Substring(2, strCur.Length - 2));
                    flCur += GlobalPara.g_DifferentialGauge.Amend;
                    flVacu = (GlobalPara.g_DifferentialGauge.VacuHi - GlobalPara.g_DifferentialGauge.VacuLo) * (flCur - 4) / (GlobalPara.g_DifferentialGauge.CurHi - GlobalPara.g_DifferentialGauge.CurLo) + GlobalPara.g_DifferentialGauge.VacuLo;
                    flVacu = Math.Abs(flVacu); // +GlobalPara.g_DifferentialGauge.Amend;
                                               //flVacu = Math.Abs(flVacu) +GlobalPara.g_DifferentialGauge.Amend;
                    result = true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(strOutput + "--" + ex.ToString());
                }
                return result;
            }
           
        }
        public bool Zero(SerialPort m_locCOM)
        {
            return true;
        }
        public bool SwitchUnit(SerialPort m_locCOM, string strUnit)
        {
            return true;
        }


    }
}
