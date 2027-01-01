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
using Modbus.Utility;

namespace AirPerformanceTestSystem.Device
{

        /// <summary>
        /// 横河负压表电压读取模块(三格8路电压模块只有485通讯)
        /// </summary>
    public class SANGE8V
    {
        private const string SANGE8V_READCMD = "010400000010F1C6";
        //Modbus_RTU通讯指令
        //  发送  010400000010F1C6
        //  接收  01 04 20 3C 26 AA AB 40 B5 6C 72 3B 5E 38 E3 3C 26 AA AB 3B DE 38 E3 3C 26 AA AB 3C 26 AA AB 3C 26 AA AB 82 60(去掉前三位,后面每4位一个浮点数,分别对应CH1~CH8)
        // 负压表量程 0-50KP 对应1~5V电压(1~5V电压用4~20mA的电流串联250欧姆电阻在模块端)  在没有电流时获取0kPa时的电压V0, 公式:(V0-V当前)/(5V-1V)=Vacuum当前/(0kPa-(-50kPa))      Vacuum当前=(V0-V当前)*50/4
        /// <summary>
        /// 读取三格电子8路电压输出的电压值，通过上面公式直接换算成真空度值
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="flVacu"></param>
        /// <returns></returns>
        public static bool ReadValue(SerialPort m_locCOM, ref float flVacu)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                int intRetryTimes = 0;
                int intReRead = 0;
               
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    byte[] m_btOutput = DataConvertUtility.HexStringToByte(SANGE8V_READCMD);
                Retry:

                    m_locCOM.DiscardInBuffer();
                    m_locCOM.Write(m_btOutput, 0, m_btOutput.Length);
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
                                GlobalPara.SaveFailLog("SANGE8V_ReadValue串口通信超时");
                                //MessageBox.Show("ADAM4012_ReadValue串口通信超时");
                                return false;
                            }
                            intRetryTimes = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 37);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    byte[] btcrcsource = new byte[35];
                    for (int i = 0; i <= 34; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                    if (btCrc[0] == btBuff[35] && btCrc[1] == btBuff[36]) //正确返回数据
                    {
                        byte[] btflVacu = { btBuff[3], btBuff[4], btBuff[5], btBuff[6] };
                        byte[] btVol = btflVacu.Reverse().ToArray();  //反序
                        float flVol = BitConverter.ToSingle(btVol, 0);
                        flVacu = (GlobalPara.g_DifferentialGauge.VacuHi - GlobalPara.g_DifferentialGauge.VacuLo) * (GlobalPara.g_DifferentialGauge.Volt0V - flVol) / 4;
                        flVacu = Math.Abs(flVacu);
                    }
                    result = true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show( ex.ToString());
                }
                return result;
            }

        }

        public static bool ReadValueVol(SerialPort m_locCOM, ref float flVol)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                int intRetryTimes = 0;
                int intReRead = 0;

                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    byte[] m_btOutput = DataConvertUtility.HexStringToByte(SANGE8V_READCMD);
                Retry:

                    m_locCOM.DiscardInBuffer();
                    m_locCOM.Write(m_btOutput, 0, m_btOutput.Length);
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
                                GlobalPara.SaveFailLog("SANGE8V_ReadValue串口通信超时");
                                //MessageBox.Show("ADAM4012_ReadValue串口通信超时");
                                return false;
                            }
                            intRetryTimes = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 37);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    byte[] btcrcsource = new byte[35];
                    for (int i = 0; i <= 34; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                    if (btCrc[0] == btBuff[35] && btCrc[1] == btBuff[36]) //正确返回数据
                    {

                        byte[] btflVacu = { btBuff[3], btBuff[4], btBuff[5], btBuff[6] };
                        byte[] btVol = btflVacu.Reverse().ToArray();  //反序
                        flVol = BitConverter.ToSingle(btVol, 0);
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
