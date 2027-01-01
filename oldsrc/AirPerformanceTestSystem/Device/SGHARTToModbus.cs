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
    /// 三格电子HART转Modbus通讯类(注意:使用三格电子的HART转Modbus模块,使用前必须要先使用三格软件先配置一下再使用,否则无法通讯)
    /// </summary>
    class SGHARTToModbus
    {
        private const string SGHARTToModbus_READCMD = "000400000028F1C5";

        /// <summary>
        /// 读取恒河负压表数据
        /// </summary>
        /// <param name="m_locCOM">串口号</param>
        /// <param name="tpVal">温度数据结构</param>
        /// <returns>读取是否成功</returns>
        public static bool ReadValue(SerialPort m_locCOM, ref float flVacu)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                int intRetryCount = 0;
                int iReRead = 0;
                int RetryTestTimes = 0;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    byte[] m_btOutput = DataConvertUtility.HexStringToByte(SGHARTToModbus_READCMD);
                Retry:
                    m_locCOM.DiscardInBuffer();
                    //do
                    //{
                        m_locCOM.Write(m_btOutput,0,m_btOutput.Length );
                        do
                        {
                            //Application.DoEvents();
                            Thread.Sleep(20);
                            intRetryCount += 1;
                            if (intRetryCount > 80)
                            {
                                iReRead += 1;
                                if (iReRead > 5)
                                {
                                    // MessageBox.Show("SGHARTToModbus_ReadValue串口通讯失败");
                                    GlobalPara.SaveFailLog("SGHARTToModbus_ReadValue串口通讯失败");
                                    return false;
                                }
                                intRetryCount = 0;
                                goto Retry;
                            }
                        }while (m_locCOM.BytesToRead < 84);

                        int Len = m_locCOM.BytesToRead;
                        byte[] btBuff = new byte[Len];
                        m_locCOM.Read(btBuff, 0, Len);

                        //byte[] btcrcsource = new byte[Len];
                        //for (int i = 0; i <= Len-1; i++)
                        //{
                        //    btcrcsource[i] = btBuff[i];
                        //}
                        //byte[] btCrc = Modbus.Utility.ModbusUtility.CalculateCrc(btcrcsource);
                        //if (btCrc[0] == btBuff[83] && btCrc[1] == btBuff[84]) //正确返回数据
                        //{
                            byte[] btflVacu = { btBuff[7], btBuff[8], btBuff[9], btBuff[10] };
                            byte[] btVol = btflVacu.Reverse().ToArray();  //反序
                            flVacu = BitConverter.ToSingle(btVol, 0);
                            flVacu=Math.Abs(flVacu);
                            RetryTestTimes += 1;
                    //} while ((flVacu > 50 || flVacu < 0.00001) && RetryTestTimes <= 2);
                        
                        if (flVacu >50 || flVacu<0.00001)
                        {
                            RetryTestTimes += 1;
                            if (RetryTestTimes > 3)
                            {
                                GlobalPara.SaveFailLog("SGHARTToModbus_ReadValue串口读数超出范围");
                                return false;
                            }
                            goto Retry;
                        }
                    //}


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
